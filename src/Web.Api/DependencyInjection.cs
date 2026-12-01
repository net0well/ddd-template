using System.Text.Json.Serialization;
using Web.Api.Http;

namespace Web.Api;

public static class DependencyInjection
{
    public static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        // Enums travel as names ("High", "NotFound"); every CommandResult has the same envelope shape.
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.Converters.Add(new CommandResultJsonConverterFactory());
        });

        // Binding errors (malformed JSON, wrong types) throw in every environment, so the exception handler
        // can answer with the standard envelope instead of an empty 400.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

        services.AddExceptionHandler<GlobalExceptionHandler>();

        // The framework reports its own errors (status code pages, built-in validation...) through the problem
        // details service. The envelope writer is registered first, so every one of them gets the envelope.
        services.AddSingleton<IProblemDetailsWriter, EnvelopeProblemDetailsWriter>();
        services.AddProblemDetails();

        return services;
    }
}
