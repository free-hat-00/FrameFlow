using Amazon.S3;
using Amazon.S3.Model;

namespace FrameFlow.AWS;

/// <summary>
/// S3 list / upload / download (us-east-2 only). The bucket comes from
/// <see cref="AwsSettings.S3Bucket"/>; every call fails fast with a
/// user-friendly message when no bucket is configured.
/// </summary>
public class S3Service : IS3Service
{
    private readonly AwsSettings _settings;
    // Client is created LAZILY on the first AWS call, never in the
    // constructor: creating it eagerly crashed the whole app at startup
    // (NullReferenceException inside AWSOptions.CreateServiceClient) when
    // the AWS profile could not be resolved, even for offline editing.
    private readonly Lazy<AmazonS3Client> _client;

    /// <summary>Creates the service. The S3 client is built lazily on first use.</summary>
    public S3Service(AwsSettings settings)
        : this(settings, new Lazy<AmazonS3Client>(() => AwsServiceFactory.CreateS3(settings)))
    {
    }

    /// <summary>Creates the service with an explicit client (dependency injection / tests).</summary>
    public S3Service(AwsSettings settings, AmazonS3Client client)
        : this(settings, new Lazy<AmazonS3Client>(() => client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private S3Service(AwsSettings settings, Lazy<AmazonS3Client> client)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<S3ObjectInfo>> ListAsync(string prefix, CancellationToken ct = default)
    {
        var bucket = RequireBucket();

        try
        {
            var results = new List<S3ObjectInfo>();
            string? continuationToken = null;

            do
            {
                var tokenForPage = continuationToken;
                var response = await AwsRetry.ExecuteAsync(async token =>
                {
                    var request = new ListObjectsV2Request
                    {
                        BucketName = bucket,
                        Prefix = prefix ?? string.Empty,
                        ContinuationToken = tokenForPage,
                    };
                    return await _client.Value.ListObjectsV2Async(request, token).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);

                results.AddRange(response.S3Objects.Select(obj =>
                    new S3ObjectInfo(obj.Key, obj.Size, obj.LastModified)));

                continuationToken = response.IsTruncated ? response.NextContinuationToken : null;
            }
            while (continuationToken is not null);

            return results;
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
                $"Couldn't list the files in the S3 bucket '{bucket}'. Check the bucket name in AWS settings and try again.",
                ex);
        }
    }

    /// <inheritdoc/>
    public async Task UploadAsync(string key, Stream data, string contentType, IDictionary<string, string>? metadata, CancellationToken ct = default)
    {
        var bucket = RequireBucket();
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Provide the S3 object key to upload to.", nameof(key));
        if (data is null)
            throw new ArgumentNullException(nameof(data));

        try
        {
            await AwsRetry.ExecuteAsync(async token =>
            {
                // Rewind a seekable stream before each attempt so a retried
                // upload re-sends from the start instead of from EOF.
                if (data.CanSeek)
                    data.Position = 0;

                var request = new PutObjectRequest
                {
                    BucketName = bucket,
                    Key = key,
                    InputStream = data,
                    ContentType = string.IsNullOrWhiteSpace(contentType)
                        ? "application/octet-stream"
                        : contentType,
                };

                if (metadata is not null)
                {
                    foreach (var pair in metadata)
                        request.Metadata.Add(pair.Key, pair.Value);
                }

                await _client.Value.PutObjectAsync(request, token).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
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
                $"Couldn't upload '{key}' to the S3 bucket '{bucket}'. Check the bucket name in AWS settings and try again.",
                ex);
        }
    }

    /// <summary>
    /// Uploads a file and stores Rekognition tags as S3 object metadata
    /// (key <c>rekognition-tags</c>, comma-separated), so tags travel with
    /// the object and can be read back without a separate Rekognition call.
    /// </summary>
    public async Task TagUploadAsync(string key, Stream data, string contentType, IEnumerable<string> tags, CancellationToken ct = default)
    {
        var metadata = new Dictionary<string, string>
        {
            ["rekognition-tags"] = string.Join(",", tags ?? Enumerable.Empty<string>()),
        };
        await UploadAsync(key, data, contentType, metadata, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<Stream> DownloadAsync(string key, CancellationToken ct = default)
    {
        var bucket = RequireBucket();
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Provide the S3 object key to download.", nameof(key));

        try
        {
            // Copy into a MemoryStream and return that, so the S3 response
            // (and its network stream) can be disposed here while the caller
            // keeps a self-contained, seekable stream.
            var memory = new MemoryStream();
            using (var response = await AwsRetry.ExecuteAsync(async token =>
            {
                var request = new GetObjectRequest
                {
                    BucketName = bucket,
                    Key = key,
                };
                return await _client.Value.GetObjectAsync(request, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false))
            {
                await response.ResponseStream.CopyToAsync(memory, ct).ConfigureAwait(false);
            }

            memory.Position = 0;
            return memory;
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
                $"Couldn't download '{key}' from the S3 bucket '{bucket}'. Check the bucket name in AWS settings and try again.",
                ex);
        }
    }

    private string RequireBucket()
    {
        if (string.IsNullOrWhiteSpace(_settings.S3Bucket))
        {
            throw new AwsServiceException(
                "No S3 bucket is set. Add your bucket name in FrameFlow's AWS settings first.");
        }

        return _settings.S3Bucket.Trim();
    }
}
