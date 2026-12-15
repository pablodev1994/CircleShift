using CircleShift.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CircleShift.Infrastructure.Moderation;

/// <summary>The <c>Moderation</c> configuration section.</summary>
public sealed class ModerationOptions
{
    public const string Section = "Moderation";

    /// <summary><c>mock</c> (default, deterministic keyword model) or <c>off</c> (rule suggestions only).</summary>
    public string Classifier { get; set; } = "mock";

    /// <summary>How long a report waits for the suggestion model before the case opens with rule suggestions only.</summary>
    public int ClassifierTimeoutSeconds { get; set; } = 3;

    /// <summary>Reports one member may file in 24 hours; more are refused with 429 <c>report.limit_reached</c>.</summary>
    public int DailyReportLimit { get; set; } = 20;

    public void Validate()
    {
        if (Classifier is not ("mock" or "off"))
        {
            throw new InvalidOperationException("Moderation:Classifier must be mock or off.");
        }

        if (ClassifierTimeoutSeconds is < 1 or > 30)
        {
            throw new InvalidOperationException("Moderation:ClassifierTimeoutSeconds must be 1-30.");
        }

        if (DailyReportLimit is < 1 or > 1000)
        {
            throw new InvalidOperationException("Moderation:DailyReportLimit must be 1-1000.");
        }
    }
}

public static class ModerationServiceCollectionExtensions
{
    public static IServiceCollection AddCircleShiftModeration(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ModerationOptions.Section).Get<ModerationOptions>() ?? new ModerationOptions();
        options.Validate();
        services.AddSingleton(options);
        services.AddSingleton<IModerationClassifier>(options.Classifier == "off" ? new NoModerationClassifier() : new MockModerationClassifier());
        services.AddScoped<ModerationService>();
        return services;
    }
}
