using System.Text;
using System.Text.Json;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using ImageMagick;

namespace FrameFlow.AWS;

/// <summary>
/// Bedrock Runtime image services (Stability AI models, us-east-2 only).
/// PNG in / PNG out. Model IDs come from <see cref="AwsSettings"/> and are
/// configurable there; the defaults are the Stability models available to
/// this project in us-east-2 (Nova Canvas / Titan Image Generator are not).
/// IMPORTANT: invoke via SYSTEM-DEFINED inference-profile IDs
/// (us.stability.*), NOT foundation-model IDs (stability.*) — Bedrock in
/// us-east-2 rejects direct model IDs with "on-demand throughput isn't
/// supported". The IAM policy must allow bedrock:InvokeModel on both the
/// foundation-model ARNs and the inference-profile ARNs
/// (arn:aws:bedrock:us-east-2:&lt;account&gt;:inference-profile/us.stability.*).
/// Inpaint is the exception: the IAM policy (v4) does not yet allow
/// us.stability.stable-image-inpaint-v1:0, so InpaintAsync fails with
/// AccessDenied until that permission is added — see its error message.
/// </summary>
public class BedrockService : IBedrockService
{
    private readonly AwsSettings _settings;
    // Client is created LAZILY on the first AWS call, never in the
    // constructor: creating it eagerly crashed the whole app at startup
    // (NullReferenceException inside AWSOptions.CreateServiceClient) when
    // the AWS profile could not be resolved, even for offline editing.
    private readonly Lazy<AmazonBedrockRuntimeClient> _client;

    /// <summary>Creates the service. The Bedrock client is built lazily on first use.</summary>
    public BedrockService(AwsSettings settings)
        : this(settings, new Lazy<AmazonBedrockRuntimeClient>(() => AwsServiceFactory.CreateBedrock(settings)))
    {
    }

    /// <summary>Creates the service with an explicit client (dependency injection / tests).</summary>
    public BedrockService(AwsSettings settings, AmazonBedrockRuntimeClient client)
        : this(settings, new Lazy<AmazonBedrockRuntimeClient>(() => client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private BedrockService(AwsSettings settings, Lazy<AmazonBedrockRuntimeClient> client)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc/>
    public async Task<byte[]> RemoveBackgroundAsync(byte[] pngBytes, CancellationToken ct = default)
    {
        if (pngBytes is null || pngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG image bytes to process.", nameof(pngBytes));

        try
        {
            // stability.stable-image-remove-background-v1:0 takes a single
            // field: the source image as base64.
            var requestJson = JsonSerializer.Serialize(new
            {
                image = Convert.ToBase64String(pngBytes),
            });

            return await InvokeModelAsync(_settings.RemoveBackgroundModelId, requestJson, ct)
                .ConfigureAwait(false);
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
                AwsErrorHints.Bedrock("remove the background", _settings, _settings.RemoveBackgroundModelId, ex),
                ex);
        }
    }

    /// <inheritdoc/>
    public async Task<byte[]> UpscaleAsync(byte[] pngBytes, int scale /* 2 or 4 */, CancellationToken ct = default)
    {
        if (pngBytes is null || pngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG image bytes to process.", nameof(pngBytes));
        if (scale is not (2 or 4))
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Upscale scale must be 2 or 4.");

        try
        {
            // Stability upscale models (conservative / creative / fast) take
            // the image plus an optional prompt and output format. The prompt
            // is omitted: it is optional for all three variants, and an empty
            // prompt string can fail request validation.
            var requestJson = JsonSerializer.Serialize(new
            {
                image = Convert.ToBase64String(pngBytes),
                output_format = "png",
            });

            var upscaled = await InvokeModelAsync(_settings.UpscaleModelId, requestJson, ct)
                .ConfigureAwait(false);

            return ResizeToScale(pngBytes, upscaled, scale);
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
                AwsErrorHints.Bedrock("upscale the image", _settings, _settings.UpscaleModelId, ex),
                ex);
        }
    }

    /// <inheritdoc/>
    public async Task<byte[]> InpaintAsync(byte[] pngBytes, byte[] maskPngBytes, string prompt, CancellationToken ct = default)
    {
        // Validation runs BEFORE any client use, so bad arguments fail fast
        // without ever touching the lazy Bedrock client.
        if (pngBytes is null || pngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG image bytes to inpaint.", nameof(pngBytes));
        if (maskPngBytes is null || maskPngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG mask bytes (white = repaint, black = keep).", nameof(maskPngBytes));

        try
        {
            var requestJson = BuildInpaintRequestJson(pngBytes, maskPngBytes, prompt);

            return await InvokeModelAsync(_settings.InpaintModelId, requestJson, ct)
                .ConfigureAwait(false);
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
            // The project's IAM policy v4 does NOT allow the inpaint model,
            // so the expected failure right now is AccessDenied — say so
            // plainly, so the user knows it is a permissions issue, not a bug.
            throw new AwsServiceException(
                IsAccessDenied(ex)
                    ? "Couldn't inpaint the image. Bedrock model access / IAM permission for the inpaint model may be missing — the current IAM policy does not allow bedrock:InvokeModel for the inpaint model (us.stability.stable-image-inpaint-v1:0). Add that permission to the policy and try again."
                    : "Couldn't inpaint the image. The image service is busy or unavailable — try again in a moment.",
                ex);
        }
    }

    /// <summary>
    /// Builds the request JSON for Stability stable-image-inpaint-v1:0 via
    /// Bedrock: the source image and mask as base64 PNG, the output format,
    /// and the prompt — omitted entirely when it is null or whitespace, since
    /// an empty prompt string can fail request validation (same rule as
    /// <see cref="UpscaleAsync"/>).
    /// Public (not internal) so the test project can call it: there is no
    /// InternalsVisibleTo in this solution.
    /// </summary>
    public static string BuildInpaintRequestJson(byte[] pngBytes, byte[] maskPngBytes, string? prompt)
    {
        if (pngBytes is null || pngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG image bytes to inpaint.", nameof(pngBytes));
        if (maskPngBytes is null || maskPngBytes.Length == 0)
            throw new ArgumentException("Provide the PNG mask bytes (white = repaint, black = keep).", nameof(maskPngBytes));

        var fields = new Dictionary<string, string>
        {
            ["image"] = Convert.ToBase64String(pngBytes),
            ["mask_image"] = Convert.ToBase64String(maskPngBytes),
            ["output_format"] = "png",
        };
        if (!string.IsNullOrWhiteSpace(prompt))
            fields["prompt"] = prompt;

        return JsonSerializer.Serialize(fields);
    }

    /// <summary>
    /// True when <paramref name="ex"/> looks like a Bedrock/IAM access-denied
    /// failure (missing bedrock:InvokeModel permission for the model).
    /// Checks both the AWS error code and the message text: Bedrock surfaces
    /// the denial as AccessDeniedException, but the exact code varies.
    /// </summary>
    private static bool IsAccessDenied(Exception ex)
    {
        if (ex is AmazonServiceException serviceEx)
        {
            var code = serviceEx.ErrorCode ?? string.Empty;
            if (code.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase)
                || code.Equals("UnauthorizedException", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return ex.Message.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Invokes a Bedrock model with a JSON body and returns the base64 image
    /// from the JSON response. Retries throttling (see <see cref="AwsRetry"/>);
    /// response-parsing failures are not retried.
    /// </summary>
    private async Task<byte[]> InvokeModelAsync(string modelId, string requestJson, CancellationToken ct)
    {
        var responseJson = await AwsRetry.ExecuteAsync(async token =>
        {
            var request = new InvokeModelRequest
            {
                ModelId = modelId,
                ContentType = "application/json",
                Accept = "application/json",
                Body = new MemoryStream(Encoding.UTF8.GetBytes(requestJson)),
            };

            var response = await _client.Value.InvokeModelAsync(request, token).ConfigureAwait(false);
            using var reader = new StreamReader(response.Body, Encoding.UTF8);
            return await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        return ExtractImageBytes(responseJson);
    }

    /// <summary>
    /// Pulls the result image out of a Bedrock image-model response.
    /// Stability remove-background / upscale models return
    /// <c>{ "image": "&lt;base64&gt;" }</c>; the other two shapes are
    /// fallbacks for other Stability models (generate: "images", SDXL:
    /// "artifacts[].base64").
    /// </summary>
    private static byte[] ExtractImageBytes(string responseJson)
    {
        using var document = JsonDocument.Parse(responseJson);
        var root = document.RootElement;

        if (root.TryGetProperty("image", out var image)
            && image.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(image.GetString()))
        {
            return Convert.FromBase64String(image.GetString()!);
        }

        if (root.TryGetProperty("images", out var images)
            && images.ValueKind == JsonValueKind.Array
            && images.GetArrayLength() > 0
            && images[0].ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(images[0].GetString()))
        {
            return Convert.FromBase64String(images[0].GetString()!);
        }

        if (root.TryGetProperty("artifacts", out var artifacts)
            && artifacts.ValueKind == JsonValueKind.Array
            && artifacts.GetArrayLength() > 0
            && artifacts[0].TryGetProperty("base64", out var base64)
            && base64.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(base64.GetString()))
        {
            return Convert.FromBase64String(base64.GetString()!);
        }

        throw new AwsServiceException(
            "The image service returned a response without an image. Try again, or pick a different model in AWS settings.");
    }

    // NOTE — fixed-scale upscale models: Stability's upscale models
    // (conservative / creative / fast) accept no scale parameter and always
    // return an image 4x the input dimensions. The API still accepts the
    // requested scale (2 or 4), so we take the model's 4x output and resize
    // it to the exact requested scale with Magick.NET (Lanczos). If a future
    // configured model ever returns a different size, the same resize step
    // normalises it, so callers always get exactly scale x input.
    private static byte[] ResizeToScale(byte[] originalPng, byte[] upscaledPng, int scale)
    {
        var info = new MagickImageInfo(originalPng);
        var targetWidth = checked(info.Width * scale);
        var targetHeight = checked(info.Height * scale);

        using var image = new MagickImage(upscaledPng);
        if (image.Width == targetWidth && image.Height == targetHeight)
            return upscaledPng;

        image.FilterType = FilterType.Lanczos;
        image.Resize(new MagickGeometry(targetWidth, targetHeight) { IgnoreAspectRatio = true });
        return image.ToByteArray(MagickFormat.Png);
    }
}
