using System.Text.Json;

namespace FrameFlow.AWS;

/// <summary>
/// FrameFlow AWS settings, stored as JSON at
/// <c>%APPDATA%\FrameFlow\aws-settings.json</c>.
/// NEVER stores credentials: authentication comes from the AWS SDK credential
/// chain (the shared credentials file, profile "ems" by default).
/// </summary>
public class AwsSettings
{
    /// <summary>AWS region for every FrameFlow call. All project resources live here; no cross-region calls.</summary>
    public string Region { get; set; } = "us-east-2";

    /// <summary>AWS shared-credentials profile name (e.g. from <c>~/.aws/credentials</c>).</summary>
    public string Profile { get; set; } = "ems";

    /// <summary>S3 bucket name for library sync / uploads. Empty until the user sets one.</summary>
    public string S3Bucket { get; set; } = "";

    /// <summary>Key prefix applied to FrameFlow uploads.</summary>
    public string S3KeyPrefix { get; set; } = "frameflow/";

    /// <summary>CloudFront distribution domain (no scheme, no trailing slash). Empty means share plain S3 URLs.</summary>
    public string CloudFrontDomain { get; set; } = "";

    /// <summary>Bedrock model for upscaling. Stability upscale models are fixed-scale (see BedrockService). MUST be an inference-profile ID (us.stability.*) — direct foundation-model IDs are rejected in us-east-2 with "on-demand throughput isn't supported".</summary>
    public string UpscaleModelId { get; set; } = "us.stability.stable-creative-upscale-v1:0";

    /// <summary>Bedrock model for background removal. MUST be an inference-profile ID (us.stability.*).</summary>
    public string RemoveBackgroundModelId { get; set; } = "us.stability.stable-image-remove-background-v1:0";

    /// <summary>Bedrock model for inpainting (repaint a masked area). MUST be an inference-profile ID (us.stability.*). NOTE: the project's IAM policy v4 does not currently allow this model — calls fail with AccessDenied until the policy grants bedrock:InvokeModel for it.</summary>
    public string InpaintModelId { get; set; } = "us.stability.stable-image-inpaint-v1:0";

    /// <summary>Whether the library auto-syncs to S3.</summary>
    public bool AutoSyncEnabled { get; set; } = false;

    /// <summary>Local folder synced with S3 when auto-sync is on. Empty means not configured.</summary>
    public string LibraryFolder { get; set; } = "";

    /// <summary>Default settings file location: <c>%APPDATA%\FrameFlow\aws-settings.json</c>.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FrameFlow",
        "aws-settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Loads settings from the default path, or fresh defaults when the file is missing or unreadable.</summary>
    public static AwsSettings Load() => Load(DefaultPath);

    /// <summary>Loads settings from <paramref name="path"/>, or fresh defaults when the file is missing or unreadable.</summary>
    public static AwsSettings Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Provide a settings file path.", nameof(path));

        try
        {
            if (!File.Exists(path))
                return new AwsSettings();

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AwsSettings>(json, JsonOptions) ?? new AwsSettings();
        }
        catch (JsonException)
        {
            // Corrupt settings file: fall back to defaults rather than
            // crashing startup. The next Save() overwrites it.
            return new AwsSettings();
        }
        catch (IOException)
        {
            return new AwsSettings();
        }
        catch (UnauthorizedAccessException)
        {
            return new AwsSettings();
        }
    }

    /// <summary>Saves settings to the default path, creating the folder if needed.</summary>
    public void Save() => Save(DefaultPath);

    /// <summary>Saves settings to <paramref name="path"/>, creating the folder if needed.</summary>
    public void Save(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Provide a settings file path.", nameof(path));

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(fullPath, json);
    }
}
