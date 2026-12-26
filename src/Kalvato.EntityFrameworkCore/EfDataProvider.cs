using Kalvato.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.EntityFrameworkCore;

/// <summary>A provider whose kind of DbContext is not known where it is used.</summary>
internal interface IEfDataProvider
{
    /// <summary>True when the panel works with this kind of DbContext.</summary>
    bool Serves(DbContext context);
}

/// <summary>Reads and writes through a DbContext of the host app.</summary>
internal sealed class EfDataProvider<TContext> : IDataProvider, IEfDataProvider where TContext : DbContext
{
    private DataModel? _model;

    public bool Serves(DbContext context) => context is TContext;

    public async Task<DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_model is null)
        {
            var (context, owned) = Open(services);
            _model = EfModelReader.Read(context.GetService<IDesignTimeModel>().Model);
            if (owned)
            {
                await context.DisposeAsync();
            }
        }

        return _model;
    }

    public async Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<IDataSession, Task<T>> work, CancellationToken cancellationToken)
    {
        var (context, owned) = Open(services);
        try
        {
            if (context.Database.CurrentTransaction is not null)
            {
                return await work(new EfSession(context));
            }

            if (!transaction)
            {
                // Some work uses the connection itself, which EF only opens for its own queries.
                await context.Database.OpenConnectionAsync(cancellationToken);
                try
                {
                    return await work(new EfSession(context));
                }
                finally
                {
                    await context.Database.CloseConnectionAsync();
                }
            }

            return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                await using var current = await context.Database.BeginTransactionAsync(cancellationToken);
                var result = await work(new EfSession(context));
                await current.CommitAsync(cancellationToken);
                return result;
            });
        }
        catch (Exception error) when (Dialect.IsCancelled(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new KalvatoException(FailureReason.Conflict, "Someone else changed or deleted this record. Load it again and repeat your change.");
        }
        catch (Exception error) when (error is not KalvatoException && Dialect.Explain(error) is { } known)
        {
            throw known;
        }
        finally
        {
            if (owned)
            {
                await context.DisposeAsync();
            }
        }
    }

    private static (TContext Context, bool Owned) Open(IServiceProvider services)
    {
        if (services.GetService<TContext>() is { } context)
        {
            return (context, false);
        }

        return services.GetService<IDbContextFactory<TContext>>() is { } factory
            ? (factory.CreateDbContext(), true)
            : throw new KalvatoConfigurationException($"{typeof(TContext).Name} is not registered. Call builder.Services.AddDbContext<{typeof(TContext).Name}>(...).");
    }
}
