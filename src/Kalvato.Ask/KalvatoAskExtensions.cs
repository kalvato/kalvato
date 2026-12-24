using Kalvato.Ask;
using Kalvato.AspNetCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kalvato.Ask
{
    /// <summary>Settings for questions in plain language.</summary>
    public sealed class KalvatoAskOptions
    {
        /// <summary>
        /// Finds the language model. By default this is the <see cref="IChatClient"/> that the app registered. Without one, people build their
        /// questions by hand and nothing is sent anywhere.
        /// </summary>
        public Func<IServiceProvider, IChatClient?> Client { get; set; } = services => services.GetService<IChatClient>();

        /// <summary>What the model should know about your business, for example "A large order is one over 1,000".</summary>
        public string? Instructions { get; set; }

        /// <summary>Questions to show as examples.</summary>
        public IList<string> Examples { get; } = [];

        /// <summary>The most questions that one person may send to the model in an hour. The model costs money.</summary>
        public int QuestionsPerHour { get; set; } = 60;

        /// <summary>The longest time to wait for the model.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers questions in plain language.</summary>
    public static class KalvatoAskServiceCollectionExtensions
    {
        /// <summary>Adds a page where people ask about the data. Register an IChatClient to let them do so in their own words.</summary>
        /// <param name="services">The service collection of the host app.</param>
        /// <param name="configure">Changes the settings.</param>
        public static IServiceCollection AddKalvatoAsk(this IServiceCollection services, Action<KalvatoAskOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.AddOptions<KalvatoAskOptions>();
            if (configure is not null)
            {
                services.Configure(configure);
            }

            services.TryAddSingleton<IQuestionReader, QuestionReader>();
            return services;
        }
    }
}
