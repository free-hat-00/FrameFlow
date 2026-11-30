using System.IO;
using System.Text.Json;
using System.Windows;
using FrameFlow.AWS;
using FrameFlow.Core.Services;
using FrameFlow.App.ViewModels;
using FrameFlow.App.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FrameFlow.App;

/// <summary>
/// Application entry point. Builds the generic Host, registers all Core and AWS
/// services plus the ViewModels, and shows MainWindow. No AWS calls happen here
/// or in any constructor — AWS is only called from async ViewModel commands.
/// </summary>
public partial class App : Application
{
    public static IHost? Host { get; private set; }

    public static string AppDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrameFlow");

    public static string AwsSettingsPath => Path.Combine(AppDataFolder, "aws-settings.json");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Directory.CreateDirectory(AppDataFolder);

        Host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                // Settings are loaded from disk here (plain JSON, never credentials).
                services.AddSingleton(LoadAwsSettings());

                // Core services (concrete names per CONTRACTS.md).
                services.AddSingleton<IAnimationLoader, AnimationLoader>();
                services.AddSingleton<IAnimationExporter, AnimationExporter>();
                services.AddSingleton<IFrameOperations, FrameOperations>();
                services.AddSingleton<IPaletteOptimizer, PaletteOptimizer>();
                services.AddSingleton<IUndoRedoService, UndoRedoService>();
                services.AddSingleton<IImageSequenceImporter, ImageSequenceImporter>();
                services.AddSingleton<IVideoImporter, VideoImporter>();
                services.AddSingleton<MaskService>();

                // AWS services. Concrete class names (BedrockService, RekognitionService,
                // S3Service, CloudFrontService) are the natural implementations of the
                // contracted interfaces; see the build-concerns note in the handoff if
                // the AWS subagent named them differently.
                services.AddSingleton<IBedrockService, BedrockService>();
                services.AddSingleton<IRekognitionService, RekognitionService>();
                services.AddSingleton<IS3Service, S3Service>();
                services.AddSingleton<ICloudFrontService, CloudFrontService>();

                // ViewModels.
                services.AddSingleton<LibraryViewModel>();
                services.AddSingleton<TimelineViewModel>();
                services.AddSingleton<MainViewModel>();
                services.AddTransient<AwsSettingsViewModel>();

                services.AddSingleton<MainWindow>();
            })
            .Build();

        await Host.StartAsync();

        var mainWindow = Host.Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (Host is not null)
        {
            await Host.StopAsync();
            Host.Dispose();
        }
        base.OnExit(e);
    }

    /// <summary>Loads AwsSettings from %APPDATA%\FrameFlow\aws-settings.json; defaults when missing/corrupt.</summary>
    public static AwsSettings LoadAwsSettings()
    {
        try
        {
            if (File.Exists(AwsSettingsPath))
            {
                var json = File.ReadAllText(AwsSettingsPath);
                var settings = JsonSerializer.Deserialize<AwsSettings>(json);
                if (settings is not null)
                    return settings;
            }
        }
        catch
        {
            // Corrupt settings file: fall through to defaults rather than crashing startup.
        }
        return new AwsSettings();
    }

    /// <summary>Saves AwsSettings to %APPDATA%\FrameFlow\aws-settings.json. Never stores credentials.</summary>
    public static void SaveAwsSettings(AwsSettings settings)
    {
        Directory.CreateDirectory(AppDataFolder);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(AwsSettingsPath, json);
    }
}
