using Amazon;
using Amazon.BedrockRuntime;
using Amazon.CloudFront;
using Amazon.Extensions.NETCore.Setup;
using Amazon.Rekognition;
using Amazon.Runtime;
using Amazon.S3;

namespace FrameFlow.AWS;

/// <summary>
/// Creates AWS service clients from <see cref="AwsSettings"/> using the AWS
/// SDK credential chain: the named shared-credentials profile (default "ems")
/// in the configured region. No credentials, keys, or identifiers are ever
/// hardcoded here — profile resolution is left entirely to the SDK.
/// </summary>
public static class AwsServiceFactory
{
    public static AmazonBedrockRuntimeClient CreateBedrock(AwsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return BuildOptions(settings).CreateServiceClient<AmazonBedrockRuntimeClient>();
    }

    public static AmazonRekognitionClient CreateRekognition(AwsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return BuildOptions(settings).CreateServiceClient<AmazonRekognitionClient>();
    }

    public static AmazonS3Client CreateS3(AwsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return BuildOptions(settings).CreateServiceClient<AmazonS3Client>();
    }

    public static AmazonCloudFrontClient CreateCloudFront(AwsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return BuildOptions(settings).CreateServiceClient<AmazonCloudFrontClient>();
    }

    private static AWSOptions BuildOptions(AwsSettings settings)
    {
        var regionName = string.IsNullOrWhiteSpace(settings.Region)
            ? "us-east-2"
            : settings.Region.Trim();

        RegionEndpoint region;
        try
        {
            region = RegionEndpoint.GetBySystemName(regionName);
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
        {
            throw new AwsServiceException(
                $"The AWS region '{regionName}' in FrameFlow's AWS settings isn't a valid region name. Check it and try again.", ex);
        }

        var options = new AWSOptions { Region = region };

        // Empty profile = fall back to the SDK default credential chain
        // (environment variables, then the default profile).
        if (!string.IsNullOrWhiteSpace(settings.Profile))
            options.Profile = settings.Profile.Trim();

        return options;
    }
}

/// <summary>
/// Shared retry policy for AWS calls: up to 4 attempts total (the initial
/// attempt plus 3 retries) with exponential backoff (2s, 4s, 8s), applied
/// only to throttling responses (ThrottlingException / HTTP 429 and friends).
/// Every other failure is thrown immediately so the caller can wrap it in
/// an <see cref="AwsServiceException"/>.
/// </summary>
internal static class AwsRetry
{
    internal const int MaxAttempts = 4;

    internal static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                return await operation(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsThrottling(ex) && attempt < MaxAttempts)
            {
                // 2s, then 4s, then 8s before the next attempt.
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }

        // Unreachable: the final attempt either returns or throws (the
        // catch filter above is false on the last attempt).
        throw new InvalidOperationException("Retry loop ended without a result.");
    }

    internal static bool IsThrottling(Exception ex)
    {
        if (ex is AmazonServiceException serviceEx)
        {
            if (serviceEx.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                return true;

            var code = serviceEx.ErrorCode ?? string.Empty;
            return code.Contains("Throttl", StringComparison.OrdinalIgnoreCase)
                || code.Equals("TooManyRequestsException", StringComparison.OrdinalIgnoreCase)
                || code.Equals("RequestLimitExceeded", StringComparison.OrdinalIgnoreCase)
                || code.Equals("ProvisionedThroughputExceededException", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
