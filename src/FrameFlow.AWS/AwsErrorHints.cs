using Amazon.Runtime;

namespace FrameFlow.AWS;

/// <summary>
/// Maps raw AWS SDK failures to user-actionable messages. The SDK throws the
/// same exception types for very different root causes (wrong bucket name,
/// missing credentials profile, IAM policy gap, Bedrock model entitlement,
/// wrong region), so every service routes its catch-all through here instead
/// of blaming one cause. Never includes credentials, keys, or raw payloads —
/// only names the user already configured (bucket, profile, region, model).
/// </summary>
internal static class AwsErrorHints
{
    internal static string S3(string operation, AwsSettings settings, string bucket, Exception ex)
    {
        var scan = Flatten(ex);
        var code = FirstErrorCode(scan);

        if (IsCredentialsFailure(scan))
            return $"Couldn't {operation}. AWS credentials for profile '{CurrentProfile(settings)}' weren't found or were rejected. "
                + "Check the profile name in AWS settings and that the profile exists in %USERPROFILE%\\.aws\\credentials."
                + Suffix(code);

        if (IsAccessDenied(scan))
            return $"Couldn't {operation}. Access was denied for the S3 bucket '{bucket}'. "
                + $"The IAM user/role behind profile '{CurrentProfile(settings)}' needs s3:ListBucket, s3:GetObject and s3:PutObject on this bucket — "
                + "check the policy's bucket name matches exactly."
                + Suffix(code);

        if (IsMissingBucket(scan))
            return $"Couldn't {operation}. The S3 bucket '{bucket}' wasn't found. "
                + $"Check the bucket name in AWS settings and that the bucket is in region '{CurrentRegion(settings)}'."
                + Suffix(code);

        if (IsRegionRedirect(scan))
            return $"Couldn't {operation}. The S3 bucket '{bucket}' lives in a different region than '{CurrentRegion(settings)}'. "
                + "Point the app's region at the bucket's region."
                + Suffix(code);

        return $"Couldn't {operation}. The storage service is busy or unavailable — try again in a moment."
            + Suffix(code);
    }

    internal static string Bedrock(string operation, AwsSettings settings, string modelId, Exception ex)
    {
        var scan = Flatten(ex);
        var code = FirstErrorCode(scan);

        if (IsCredentialsFailure(scan))
            return $"Couldn't {operation}. AWS credentials for profile '{CurrentProfile(settings)}' weren't found or were rejected. "
                + "Check the profile name in AWS settings and that the profile exists in %USERPROFILE%\\.aws\\credentials."
                + Suffix(code);

        if (IsModelIdRejected(scan))
            return $"Couldn't {operation}. Bedrock rejected the model ID '{modelId}'. "
                + "Use a system-defined inference-profile ID (us.stability.*), not a foundation-model ID (stability.*)."
                + Suffix(code);

        if (IsAccessDenied(scan) || IsModelAccessDenied(scan))
            return $"Couldn't {operation}. Bedrock denied access to '{modelId}'. "
                + "Two things must both be true: the IAM policy must allow bedrock:InvokeModel on this inference profile, "
                + "AND model access must be granted in the Bedrock console (region us-east-2, Model access)."
                + Suffix(code);

        if (IsThrottling(scan))
            return $"Couldn't {operation}. The image service is throttled right now — wait a moment and try again."
                + Suffix(code);

        return $"Couldn't {operation}. The image service is busy or unavailable — try again in a moment."
            + Suffix(code);
    }

    internal static string Rekognition(string operation, AwsSettings settings, Exception ex)
    {
        var scan = Flatten(ex);
        var code = FirstErrorCode(scan);

        if (IsCredentialsFailure(scan))
            return $"Couldn't {operation}. AWS credentials for profile '{CurrentProfile(settings)}' weren't found or were rejected. "
                + "Check the profile name in AWS settings and that the profile exists in %USERPROFILE%\\.aws\\credentials."
                + Suffix(code);

        if (IsAccessDenied(scan))
            return $"Couldn't {operation}. Rekognition access was denied. "
                + $"The IAM user/role behind profile '{CurrentProfile(settings)}' needs the rekognition:DetectLabels permission."
                + Suffix(code);

        return $"Couldn't {operation}. The recognition service is busy or unavailable — try again in a moment."
            + Suffix(code);
    }

    // ---- Classification over the whole exception chain (the SDK nests) ----

    private static List<Exception> Flatten(Exception ex)
    {
        var list = new List<Exception>();
        for (var current = ex; current is not null; current = current.InnerException)
            list.Add(current);
        if (ex is AggregateException aggregate)
            list.AddRange(aggregate.InnerExceptions);
        return list;
    }

    private static string CombinedText(List<Exception> chain) =>
        string.Join(" | ", chain.Select(e =>
            (e is AmazonServiceException service ? service.ErrorCode + " " : "")
            + e.GetType().Name + " " + e.Message));

    private static string? FirstErrorCode(List<Exception> chain) =>
        chain.OfType<AmazonServiceException>()
            .Select(e => e.ErrorCode)
            .FirstOrDefault(code => !string.IsNullOrWhiteSpace(code));

    private static bool IsCredentialsFailure(List<Exception> chain)
    {
        if (chain.Any(e => e is AmazonClientException))
            return true;
        var text = CombinedText(chain);
        return ContainsAny(text,
            "profile", "credential", "security token", "InvalidAccessKeyId",
            "ExpiredToken", "UnrecognizedClient", "UnauthorizedAccess",
            "No RegionEndpoint");
    }

    private static bool IsAccessDenied(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "AccessDenied", "Access Denied", "Forbidden", "not authorized",
            "is not authorized", "403");
    }

    private static bool IsModelAccessDenied(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "don't have access to the model", "do not have access to the model",
            "ModelAccessDenied", "ModelNotReady");
    }

    private static bool IsModelIdRejected(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "on-demand throughput isn't supported", "on-demand throughput is not supported",
            "model identifier is invalid", "ValidationException");
    }

    private static bool IsMissingBucket(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "NoSuchBucket", "InvalidBucketName", "NoSuchKey", "NotFound", " 404");
    }

    private static bool IsRegionRedirect(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "PermanentRedirect", "301", "must be addressed using the specified endpoint",
            "AuthorizationHeaderMalformed");
    }

    private static bool IsThrottling(List<Exception> chain)
    {
        var text = CombinedText(chain);
        return ContainsAny(text,
            "Throttl", "TooManyRequests", "RequestLimitExceeded",
            "ProvisionedThroughputExceeded", " 429");
    }

    private static bool ContainsAny(string text, params string[] fragments) =>
        fragments.Any(fragment => text.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string CurrentProfile(AwsSettings settings) =>
        string.IsNullOrWhiteSpace(settings.Profile) ? "ems" : settings.Profile.Trim();

    private static string CurrentRegion(AwsSettings settings) =>
        string.IsNullOrWhiteSpace(settings.Region) ? "us-east-2" : settings.Region.Trim();

    private static string Suffix(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "" : $" (AWS error: {code.Trim()})";
}
