using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using FrameFlow.AWS;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="AwsSettings"/>: contract defaults and JSON round-trip
/// through a temp file. These tests NEVER call any live AWS service — they only
/// exercise the settings object and System.Text.Json.
///
/// NOTE (assumption): CONTRACTS.md fixes the AwsSettings properties and the
/// settings-file location (%APPDATA%\FrameFlow\aws-settings.json) but does not
/// name Load/Save methods, so this file round-trips the object with
/// System.Text.Json directly instead of guessing a method name. If the AWS
/// subagent adds Load/Save helpers, a test calling them can be added on top.
/// </summary>
public class AwsSettingsTests
{
    [Fact]
    public void Defaults_RegionIsUsEast2_AndProfileIsEms()
    {
        var settings = new AwsSettings();

        Assert.Equal("us-east-2", settings.Region);
        Assert.Equal("ems", settings.Profile);
    }

    [Fact]
    public void Defaults_StabilityModelIds_AreSet()
    {
        // Bedrock in us-east-2 only supports SYSTEM-DEFINED inference-profile
        // IDs for these Stability models (see BedrockService) — NOT the
        // foundation-model IDs.
        var settings = new AwsSettings();

        Assert.Equal("us.stability.stable-image-remove-background-v1:0", settings.RemoveBackgroundModelId);
        Assert.Equal("us.stability.stable-creative-upscale-v1:0", settings.UpscaleModelId);
    }

    [Fact]
    public void Defaults_S3AndSync_AreEmptyAndDisabled()
    {
        var settings = new AwsSettings();

        Assert.Equal("", settings.S3Bucket);
        Assert.Equal("frameflow/", settings.S3KeyPrefix);
        Assert.Equal("", settings.CloudFrontDomain);
        Assert.Equal("", settings.LibraryFolder);
        Assert.False(settings.AutoSyncEnabled);
    }

    [Fact]
    public void JsonRoundTrip_DefaultSettings_SurviveWriteAndRead()
    {
        var path = TempPath();
        try
        {
            var original = new AwsSettings();
            File.WriteAllText(path, JsonSerializer.Serialize(original));

            var restored = JsonSerializer.Deserialize<AwsSettings>(File.ReadAllText(path));

            Assert.NotNull(restored);
            Assert.Equal(original.Region, restored.Region);
            Assert.Equal(original.Profile, restored.Profile);
            Assert.Equal(original.S3Bucket, restored.S3Bucket);
            Assert.Equal(original.S3KeyPrefix, restored.S3KeyPrefix);
            Assert.Equal(original.CloudFrontDomain, restored.CloudFrontDomain);
            Assert.Equal(original.UpscaleModelId, restored.UpscaleModelId);
            Assert.Equal(original.RemoveBackgroundModelId, restored.RemoveBackgroundModelId);
            Assert.Equal(original.AutoSyncEnabled, restored.AutoSyncEnabled);
            Assert.Equal(original.LibraryFolder, restored.LibraryFolder);
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [Fact]
    public void JsonRoundTrip_CustomValues_SurviveWriteAndRead()
    {
        var path = TempPath();
        try
        {
            var original = new AwsSettings
            {
                Region = "us-east-2",
                Profile = "ems",
                S3Bucket = "my-frameflow-bucket",
                S3KeyPrefix = "exports/",
                CloudFrontDomain = "d111111abcdef8.cloudfront.net",
                UpscaleModelId = "stability.stable-creative-upscale-v1:0",
                RemoveBackgroundModelId = "stability.stable-image-remove-background-v1:0",
                AutoSyncEnabled = true,
                LibraryFolder = @"C:\FrameFlow\Library",
            };
            File.WriteAllText(path, JsonSerializer.Serialize(original));

            var restored = JsonSerializer.Deserialize<AwsSettings>(File.ReadAllText(path));

            Assert.NotNull(restored);
            Assert.Equal("my-frameflow-bucket", restored.S3Bucket);
            Assert.Equal("exports/", restored.S3KeyPrefix);
            Assert.Equal("d111111abcdef8.cloudfront.net", restored.CloudFrontDomain);
            Assert.Equal("stability.stable-creative-upscale-v1:0", restored.UpscaleModelId);
            Assert.True(restored.AutoSyncEnabled);
            Assert.Equal(@"C:\FrameFlow\Library", restored.LibraryFolder);
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [Fact]
    public void Settings_ContainNoCredentialShapedProperties()
    {
        // FrameFlow must NEVER store credentials in aws-settings.json.
        // Guard the shape: no property may look like a key, secret or password.
        var suspicious = typeof(AwsSettings).GetProperties()
            .Select(p => p.Name)
            .Where(name =>
                name.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("AccessKey", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Token", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Empty(suspicious);
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"frameflow-aws-settings-{Guid.NewGuid():N}.json");

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup only.
        }
    }
}
