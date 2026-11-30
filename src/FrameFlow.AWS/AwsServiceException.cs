namespace FrameFlow.AWS;

/// <summary>
/// Thrown when an AWS operation fails. <see cref="Exception.Message"/> is
/// written for the user (no identifiers, keys, or raw service payloads);
/// the technical detail is preserved on <see cref="Exception.InnerException"/>.
/// </summary>
public class AwsServiceException : Exception
{
    public AwsServiceException(string message)
        : base(message)
    {
    }

    public AwsServiceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
