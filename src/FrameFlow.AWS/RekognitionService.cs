using Amazon.Rekognition;
using Amazon.Rekognition.Model;

namespace FrameFlow.AWS;

/// <summary>
/// Rekognition label / object detection (us-east-2 only).
/// Results are returned most-confident first.
/// </summary>
public class RekognitionService : IRekognitionService
{
    /// <summary>Minimum confidence (0-100) for a label or object to be returned.</summary>
    private const float MinConfidence = 50f;

    private readonly AwsSettings _settings;
    // Client is created LAZILY on the first AWS call, never in the
    // constructor: creating it eagerly crashed the whole app at startup
    // (NullReferenceException inside AWSOptions.CreateServiceClient) when
    // the AWS profile could not be resolved, even for offline editing.
    private readonly Lazy<AmazonRekognitionClient> _client;

    /// <summary>Creates the service. The Rekognition client is built lazily on first use.</summary>
    public RekognitionService(AwsSettings settings)
        : this(settings, new Lazy<AmazonRekognitionClient>(() => AwsServiceFactory.CreateRekognition(settings)))
    {
    }

    /// <summary>Creates the service with an explicit client (dependency injection / tests).</summary>
    public RekognitionService(AwsSettings settings, AmazonRekognitionClient client)
        : this(settings, new Lazy<AmazonRekognitionClient>(() => client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private RekognitionService(AwsSettings settings, Lazy<AmazonRekognitionClient> client)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DetectedLabel>> DetectLabelsAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        ValidateImage(imageBytes);

        try
        {
            var response = await AwsRetry.ExecuteAsync(async token =>
            {
                var request = new DetectLabelsRequest
                {
                    Image = new Image { Bytes = new MemoryStream(imageBytes) },
                    MaxLabels = 20,
                    MinConfidence = MinConfidence,
                };
                return await _client.Value.DetectLabelsAsync(request, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);

            return response.Labels
                .Select(label => new DetectedLabel(label.Name, label.Confidence))
                .OrderByDescending(label => label.Confidence)
                .ToList();
        }
        catch (AwsServiceException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AwsServiceException(
                "Couldn't analyse the image. The recognition service is busy or unavailable — try again in a moment.",
                ex);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DetectedObject>> DetectObjectsAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        ValidateImage(imageBytes);

        try
        {
            var response = await AwsRetry.ExecuteAsync(async token =>
            {
                // NOTE: Rekognition has no DetectObjects API. Object detection
                // is done via DetectLabels: each returned Label carries
                // Instances, and each instance has its own confidence and
                // bounding box (Left/Top/Width/Height as fractions).
                var request = new DetectLabelsRequest
                {
                    Image = new Image { Bytes = new MemoryStream(imageBytes) },
                    MaxLabels = 20,
                    MinConfidence = MinConfidence,
                };
                return await _client.Value.DetectLabelsAsync(request, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);

            // DetectLabels groups results by label; each label carries
            // Instances, and each instance carries its own confidence and
            // bounding box (Left/Top/Width/Height as fractions of the image).
            var objects = new List<DetectedObject>();
            foreach (var label in response.Labels)
            {
                foreach (var instance in label.Instances)
                {
                    var box = instance.BoundingBox;
                    objects.Add(new DetectedObject(
                        label.Name,
                        instance.Confidence,
                        box.Left,
                        box.Top,
                        box.Width,
                        box.Height));
                }
            }

            return objects
                .OrderByDescending(obj => obj.Confidence)
                .ToList();
        }
        catch (AwsServiceException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AwsServiceException(
                "Couldn't find objects in the image. The recognition service is busy or unavailable — try again in a moment.",
                ex);
        }
    }

    private static void ValidateImage(byte[] imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            throw new ArgumentException("Provide the image bytes to analyse.", nameof(imageBytes));
    }
}
