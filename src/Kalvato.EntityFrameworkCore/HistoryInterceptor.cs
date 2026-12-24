using System.Runtime.CompilerServices;
using System.Security.Claims;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.EntityFrameworkCore;

/// <summary>Records what the host app changes with SaveChanges. Changes made in the panel are recorded by the panel.</summary>
internal sealed class HistoryInterceptor(IServiceProvider services, string panel) : SaveChangesInterceptor
{
    private static readonly AsyncLocal<bool> Own = new();

    private readonly ConditionalWeakTable<DbContext, Pending> _pending = [];

    /// <summary>Saves a change that the panel records itself.</summary>
    public static async Task SaveOwnAsync(DbContext context, CancellationToken cancellationToken)
    {
        // The value is gone again when this method ends.
        Own.Value = true;
        await context.SaveChangesAsync(cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Wait(() => StartAsync(eventData.Context, CancellationToken.None));
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await StartAsync(eventData.Context, cancellationToken);
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Wait(() => FinishAsync(eventData.Context, CancellationToken.None));
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await FinishAsync(eventData.Context, cancellationToken);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Wait(() => CancelAsync(eventData.Context));

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default) => CancelAsync(eventData.Context);

    public override void SaveChangesCanceled(DbContextEventData eventData) => Wait(() => CancelAsync(eventData.Context));

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default) => CancelAsync(eventData.Context);

    private static void Wait(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    /// <summary>Reads the old values, before anything is written.</summary>
    private async Task StartAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null || Own.Value)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        var entries = context.ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var source = services.GetService<IPanelSource>() ?? throw new KalvatoConfigurationException("UseKalvatoHistory needs a panel. Call builder.Services.AddKalvato(...).");
        await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var engine = await source.FindAsync(panel, cancellationToken);
        var resources = new Dictionary<Type, ResourceDefinition>();
        foreach (var resource in engine.Panel.Resources.Where(resource => resource.Entity.ClrType is not null && resource.Provider is IEfDataProvider provider && provider.Serves(context)))
        {
            if (!resources.ContainsKey(resource.Entity.ClrType!) && resource.KeepsHistory && await engine.HasHistoryAsync(scope.ServiceProvider, resource, cancellationToken))
            {
                resources[resource.Entity.ClrType!] = resource;
            }
        }

        var pending = new Pending();
        var removed = new List<EntityEntry>();
        foreach (var entry in entries)
        {
            if (resources.TryGetValue(entry.Metadata.ClrType, out var resource) && !entry.Metadata.IsOwned())
            {
                if (entry.State == EntityState.Deleted)
                {
                    removed.Add(entry);
                }
                else if (entry.State == EntityState.Added)
                {
                    pending.Added.Add((resource, entry));
                    pending.Names[entry] = [.. entry.Properties.Where(property => property.CurrentValue is not null).Select(property => property.Metadata.Name)];
                }
                else
                {
                    var text = ValueCodec.WriteKey(Key(resource.Entity, entry));
                    pending.Changed.TryAdd((resource, text), null);

                    // Values that are not kept cannot be compared later, so EF says whether they changed.
                    pending.Hidden.Add((resource, text, [.. entry.Properties.Where(property => property.IsModified && !Equals(property.OriginalValue, property.CurrentValue)).Select(property => property.Metadata.Name)]));
                }
            }
            else if (entry.Metadata.FindOwnership() is { PrincipalEntityType: { } owner } ownership && resources.TryGetValue(owner.ClrType, out var parent))
            {
                // An owned value is part of the record that owns it.
                var key = ownership.Properties.Select(property => entry.Property(property.Name)).ToList();
                if (!key.Exists(property => property.IsTemporary))
                {
                    pending.Changed.TryAdd((parent, ValueCodec.WriteKey(key.Select(property => property.CurrentValue))), null);
                }
            }
            else
            {
                AddLinks(context, entry, resources, pending);
            }
        }

        if (removed.Count + pending.Added.Count + pending.Changed.Count + pending.Links.Count == 0)
        {
            return;
        }

        if (context.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null && (context.GetService<IDbContextTransactionManager>() as ITransactionEnlistmentManager)?.EnlistedTransaction is null)
        {
            if (context.Database.CreateExecutionStrategy().RetriesOnFailure)
            {
                throw new KalvatoConfigurationException(
                    "UseKalvatoHistory saves a change and its history in one transaction, and EnableRetryOnFailure needs to know where that starts. " +
                    "Run the change inside Database.CreateExecutionStrategy().ExecuteAsync(...) and begin a transaction there.");
            }

            pending.Transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            var user = new KalvatoContext(source.User ?? new ClaimsPrincipal(new ClaimsIdentity()), services, cancellationToken) { Origin = Origin.System };
            var recorder = pending.Recorder = new RecordingSession(new EfSession(context), user, engine.Panel);
            foreach (var (resource, key) in pending.Changed.Keys.ToList())
            {
                pending.Changed[(resource, key)] = await recorder.ReadAsync(resource.Entity, ValueCodec.ReadKey(resource.Entity, key)!, cancellationToken);
            }

            var removals = new List<Removal>();
            foreach (var entry in removed)
            {
                var entity = resources[entry.Metadata.ClrType].Entity;
                removals.Add(await recorder.CollectAsync(entity, Key(entity, entry), cancellationToken));
            }

            // EF also lists the linked records that go with a record. They belong to that record.
            var inner = removals.SelectMany(removal => removal.Rows.Skip(1)).Select(row => (row.Entity, row.Key)).ToHashSet();
            pending.Removals.AddRange(removals.Where(removal => removal.Rows.Count > 0 && !inner.Contains((removal.Rows[0].Entity, removal.Rows[0].Key))));
        }
        catch
        {
            await pending.StopAsync();
            throw;
        }

        _pending.AddOrUpdate(context, pending);
    }

    /// <summary>Reads the new values and writes the history, still in the same transaction.</summary>
    private async Task FinishAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null || Own.Value || !_pending.TryGetValue(context, out var pending))
        {
            return;
        }

        _pending.Remove(context);
        try
        {
            var recorder = pending.Recorder!;
            foreach (var removal in pending.Removals)
            {
                recorder.Note(removal);
            }

            foreach (var (resource, entry) in pending.Added)
            {
                var key = Key(resource.Entity, entry);
                recorder.Note(resource.Entity, key, null, await recorder.ReadAsync(resource.Entity, key, cancellationToken));
                recorder.NoteHidden(resource.Entity, ValueCodec.WriteKey(key), pending.Names[entry]);
            }

            foreach (var ((resource, text), before) in pending.Changed)
            {
                var key = ValueCodec.ReadKey(resource.Entity, text)!;
                if (before is not null && await recorder.ReadAsync(resource.Entity, key, cancellationToken) is { } after)
                {
                    recorder.Note(resource.Entity, key, before, after);
                }
            }

            foreach (var (resource, text, names) in pending.Hidden)
            {
                recorder.NoteHidden(resource.Entity, text, names);
            }

            var gone = pending.Removals.SelectMany(removal => removal.Rows).Select(row => (row.Entity, row.Key)).ToHashSet();
            foreach (var link in pending.Links)
            {
                var key = link.Key.ConvertAll(property => property.CurrentValue!);
                var target = link.Target.ConvertAll(property => property.CurrentValue!);
                if (!gone.Contains((HistoryRow.NameOf(link.Entity), HistoryRow.KeyOf(ValueCodec.WriteKey(key)))))
                {
                    recorder.NoteLink(new LinkedFrom(link.Entity, key, link.Navigation), target, link.IsAdded);
                }
            }

            await recorder.FinishAsync(cancellationToken);
            if (pending.Transaction is { } transaction)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        finally
        {
            await pending.StopAsync();
        }
    }

    private async Task CancelAsync(DbContext? context)
    {
        if (context is not null && !Own.Value && _pending.TryGetValue(context, out var pending))
        {
            _pending.Remove(context);
            await pending.StopAsync();
        }
    }

    private static List<object> Key(EntityModel entity, EntityEntry entry) => [.. entity.Key.Select(name => entry.Property(name).CurrentValue!)];

    /// <summary>A row between two tables is a link of the records on both sides.</summary>
    private static void AddLinks(DbContext context, EntityEntry entry, Dictionary<Type, ResourceDefinition> resources, Pending pending)
    {
        if (entry.State == EntityState.Modified)
        {
            return;
        }

        foreach (var (type, resource) in resources)
        {
            foreach (var navigation in context.Model.FindEntityType(type)?.GetSkipNavigations().Where(item => item.JoinEntityType == entry.Metadata) ?? [])
            {
                if (resource.Entity.FindNavigation(navigation.Name) is { } known)
                {
                    pending.Links.Add(new(resource.Entity, known, Read(navigation.ForeignKey), Read(navigation.Inverse.ForeignKey), entry.State == EntityState.Added));
                }
            }
        }

        List<PropertyEntry> Read(IForeignKey key) => [.. key.Properties.Select(property => entry.Property(property.Name))];
    }

    private sealed record Link(EntityModel Entity, NavigationModel Navigation, List<PropertyEntry> Key, List<PropertyEntry> Target, bool IsAdded);

    /// <summary>What one call of SaveChanges is about to do.</summary>
    private sealed class Pending
    {
        public RecordingSession? Recorder { get; set; }

        public IDbContextTransaction? Transaction { get; set; }

        public List<(ResourceDefinition Resource, EntityEntry Entry)> Added { get; } = [];

        public Dictionary<(ResourceDefinition Resource, string Key), Dictionary<string, object?>?> Changed { get; } = [];

        /// <summary>Which values of a new record are filled in.</summary>
        public Dictionary<EntityEntry, IReadOnlyList<string>> Names { get; } = [];

        /// <summary>Which values of an existing record change.</summary>
        public List<(ResourceDefinition Resource, string Key, IReadOnlyList<string> Names)> Hidden { get; } = [];

        public List<Removal> Removals { get; } = [];

        public List<Link> Links { get; } = [];

        public async Task StopAsync()
        {
            if (Transaction is { } transaction)
            {
                Transaction = null;
                await transaction.DisposeAsync();
            }
        }
    }
}
