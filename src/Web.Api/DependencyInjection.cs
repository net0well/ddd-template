using System.Text.Json.Serialization;
using Application.Abstractions.DependencyInjection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Web.Api.Http;

namespace Web.Api;

public static class DependencyInjection
{
    public static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        // Kestrel's options and limits from the "Kestrel" section, e.g. Limits:MaxRequestBodySize (1 MB in
        // appsettings.json, instead of Kestrel's 30 MB: binding reads the whole body before validation runs). The
        // host itself reads only the endpoints from that section.
        services.AddOptions<KestrelServerOptions>().BindConfiguration("Kestrel");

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

        // IInject* classes of Web.Api, as every other layer registers its own.
        services.AddInjectableServices(typeof(DependencyInjection).Assembly);

        return services;
    }
}
