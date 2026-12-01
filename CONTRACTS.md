# FrameFlow — Shared Contracts (MUST FOLLOW)

Target: C# WPF, .NET 8, `net8.0-windows`, `UseWPF`, nullable enable, implicit usings.
Root namespace: `FrameFlow`. Solution file at `~/workspace/frameflow/FrameFlow.sln`.
Projects (all under `~/workspace/frameflow/`):
- `src/FrameFlow.Core/FrameFlow.Core.csproj` — NO reference to App or AWS. References Magick.NET-Q16-AnyCPU only.
- `src/FrameFlow.AWS/FrameFlow.AWS.csproj` — references Core, AWSSDK.BedrockRuntime, AWSSDK.Rekognition, AWSSDK.S3, AWSSDK.CloudFront. NO reference to App.
- `src/FrameFlow.App/FrameFlow.App.csproj` — WPF app, references Core + AWS, MahApps.Metro, CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting.
- `tests/FrameFlow.Tests/FrameFlow.Tests.csproj` — xUnit, references Core (+ AWS only for settings/model tests that do NOT call AWS).

## Core public API (FrameFlow.Core) — exact names, do not rename
Namespace `FrameFlow.Core.Models`:
- `enum AnimationFormat { Gif, Apng, WebP, Unknown }`
- `enum ExportQuality { Low, Medium, High }`
- `record FrameMetadata(int Width, int Height, int FrameCount, long FileSizeBytes, string FormatName, string ColorDepth, int LoopCount)`
- `class AnimatedFrame { public MagickImage Image {get;set;} public int DelayMilliseconds {get;set;} public AnimatedFrame(MagickImage image, int delayMs) }` — Image is owned by the frame; Clone() deep-copies.
- `class AnimatedDocument { public List<AnimatedFrame> Frames {get;} public int Width {get;set;} public int Height {get;set;} public AnimationFormat Format {get;set;} public int LoopCount {get;set;} public string? FilePath {get;set;} public FrameMetadata? Metadata {get;set;} public AnimatedFrame? CurrentFrame ... (optional) public AnimatedDocument Clone(); public void AddFrame(AnimatedFrame f); public void RemoveAt(int i); public void DuplicateAt(int i); public void Move(int from, int to); }`

Namespace `FrameFlow.Core.Services`:
- `interface IAnimationLoader { Task<AnimatedDocument> LoadAsync(string path, CancellationToken ct = default); bool CanLoad(string path); }`
- `interface IAnimationExporter { Task SaveAsync(AnimatedDocument doc, string path, AnimationFormat format, ExportOptions options, CancellationToken ct = default); }`
- `class ExportOptions { public ExportQuality Quality {get;set;} = Medium; public int GifPaletteSize {get;set;} = 256; public string GifDither {get;set;} = "FloydSteinberg"; public string GifMatteColor {get;set;} = "#FFFFFF"; public bool PreserveAlpha {get;set;} = true; public int? TargetWidth {get;set;} public int? TargetHeight {get;set;} }`
- `interface IFrameOperations { void Crop(AnimatedDocument doc, MagickGeometry geo, bool allFrames, int frameIndex); void Resize(AnimatedDocument doc, int w, int h, bool allFrames, int frameIndex); void Rotate(AnimatedDocument doc, int degrees, bool allFrames, int frameIndex); void FlipHorizontal(AnimatedDocument doc, bool allFrames, int frameIndex); void FlipVertical(AnimatedDocument doc, bool allFrames, int frameIndex); void SetDelay(AnimatedDocument doc, int frameIndex, int delayMs); }`
- `interface IPaletteOptimizer { MagickImage Quantize(MagickImage image, int colors, string dither); int CountColors(MagickImage image); }`
- `interface IUndoRedoService { bool CanUndo {get;} bool CanRedo {get;} int Count {get;} void Push(AnimatedDocument snapshot); AnimatedDocument? Undo(AnimatedDocument current); AnimatedDocument? Redo(AnimatedDocument current); void Clear(); }` — max 50 snapshots, oldest dropped.
- `interface IImageSequenceImporter { Task<AnimatedDocument> ImportAsync(IEnumerable<string> files, int delayMs, CancellationToken ct = default); }`
- `interface IVideoImporter { bool IsAvailable(); Task<AnimatedDocument> ImportAsync(string videoPath, int maxFrames, CancellationToken ct = default); }` — use ffmpeg if present on PATH, else throw NotSupportedException with a clear message. Do NOT bundle ffmpeg.
- `static class FormatDetection { public static AnimationFormat Detect(string path); public static AnimationFormat FromExtension(string ext); }`
- `class MaskService` (Core, no AWS): `MagickImage Feather(MagickImage mask, double radius); MagickImage ExpandContract(MagickImage mask, int pixels); MagickImage Invert(MagickImage mask); MagickImage MagicWand(MagickImage image, int x, int y, double tolerance); MagickImage ApplyMask(MagickImage image, MagickImage mask);`

Core loader MUST: use Magick.NET `MagickImageCollection`, preserve per-frame delay (GIF hundredths -> ms, APNG/WebP delay), preserve alpha, set LoopCount from GIF/APNG/WebP iteration count (0 = infinite), handle GIF/APNG/WebP natively. Exporter MUST: write GIF with palette + dither + 1-bit transparency via matte color, APNG + WebP with alpha preserved, set per-frame delay + loop count.

## AWS public API (FrameFlow.AWS) — exact names
Namespace `FrameFlow.AWS`:
- `class AwsSettings { public string Region {get;set;} = "us-east-2"; public string Profile {get;set;} = "ems"; public string S3Bucket {get;set;} = ""; public string S3KeyPrefix {get;set;} = "frameflow/"; public string CloudFrontDomain {get;set;} = ""; public string UpscaleModelId {get;set;} = "us.stability.stable-creative-upscale-v1:0"; public string RemoveBackgroundModelId {get;set;} = "us.stability.stable-image-remove-background-v1:0"; public bool AutoSyncEnabled {get;set;} = false; public string LibraryFolder {get;set;} = ""; }` — load/save JSON to `%APPDATA%\FrameFlow\aws-settings.json`, NEVER store credentials. Model IDs MUST be system-defined inference-profile IDs (`us.stability.*`): Bedrock in us-east-2 rejects foundation-model IDs (`stability.*`) with "on-demand throughput isn't supported".
- `interface IBedrockService { Task<byte[]> RemoveBackgroundAsync(byte[] pngBytes, CancellationToken ct = default); Task<byte[]> UpscaleAsync(byte[] pngBytes, int scale /*2 or 4*/, CancellationToken ct = default); }` — Bedrock Runtime InvokeModel, Stability models, us-east-2 only, model IDs from AwsSettings. PNG in / PNG out. Retry 3x with exponential backoff on throttling.
- `interface IRekognitionService { Task<IReadOnlyList<DetectedLabel>> DetectLabelsAsync(byte[] imageBytes, CancellationToken ct = default); Task<IReadOnlyList<DetectedObject>> DetectObjectsAsync(byte[] imageBytes, CancellationToken ct = default); }` with `record DetectedLabel(string Name, float Confidence); record DetectedObject(string Name, float Confidence, float Left, float Top, float Width, float Height);` — there is no Rekognition DetectObjects API or `rekognition:DetectObjects` IAM action: `DetectObjectsAsync` is implemented via `DetectLabels` instances/bounding boxes, and IAM needs only `rekognition:DetectLabels`.
- `interface IS3Service { Task<IReadOnlyList<S3ObjectInfo>> ListAsync(string prefix, CancellationToken ct = default); Task UploadAsync(string key, Stream data, string contentType, IDictionary<string,string>? metadata, CancellationToken ct = default); Task<Stream> DownloadAsync(string key, CancellationToken ct = default); }` with `record S3ObjectInfo(string Key, long Size, DateTime LastModified);`
- `interface ICloudFrontService { string GetShareableUrl(string s3Key); }` — `https://{CloudFrontDomain}/{key}` if domain set, else `https://{bucket}.s3.us-east-2.amazonaws.com/{key}`.
- `class AwsServiceFactory { public static AmazonBedrockRuntimeClient CreateBedrock(AwsSettings s); ... }` — use `Amazon.Extensions.NETCore.Setup` / `AWSOptions` with Profile + Region, NO hardcoded keys. All AWS calls: try/catch -> throw `AwsServiceException` (custom, in FrameFlow.AWS) with user-friendly message.
- Smart cutout flow lives in App ViewModel, not AWS: Rekognition DetectLabels (object instances) -> largest object bounding box -> Core mask -> Bedrock RemoveBackground -> apply transparency.

## App (FrameFlow.App) — exact expectations
- `App.xaml` / `App.xaml.cs`: MahApps.Metro dark theme, `Microsoft.Extensions.Hosting` Host builder, DI registrations: Core services (AnimationLoader, AnimationExporter, FrameOperations, PaletteOptimizer, UndoRedoService, ImageSequenceImporter, VideoImporter, MaskService), AWS services (AwsSettings loaded from %APPDATA%, Bedrock/Rekognition/S3/CloudFront), MainViewModel singleton.
- `MainWindow.xaml` + `MainWindowViewModel.cs` (CommunityToolkit.Mvvm, `[ObservableProperty]`, `[RelayCommand]`): layout Grid — top Menu (File: Open/Save/Save As/Export/Recent Files/Exit; Edit: Undo/Redo; View; AWS: Settings, Upload to S3), left Library+S3 panel, center canvas (Image + playback), right Properties/Metadata panel, bottom Timeline (ItemsControl of frame thumbnails, drag-drop reorder).
- ViewModels: `MainViewModel`, `LibraryViewModel`, `TimelineViewModel`, `AwsSettingsViewModel`, `PlaybackViewModel` (or playback inside MainViewModel — pick one, document it). Playback: DispatcherTimer, speed 0.25–4x, play/pause/stop, step +/- , loop count, zoom fit/100%/200%/custom + pan (ScrollViewer).
- Shortcuts: Space play/pause, Left/Right step, Ctrl+Z/Y, Ctrl+S, Ctrl+E. Drag-drop files onto window. Recent files persisted to %APPDATA%\FrameFlow\recent.json (max 10).
- Views in `Views/`: MainWindow, AwsSettingsWindow, LibraryPanel, TimelinePanel, MetadataPanel. Use MahApps.Metro `MetroWindow`.
- Do NOT call AWS in constructors. All AWS calls async with progress + error dialog (MahApps dialog or MessageBox).

## Tests (FrameFlow.Tests)
- xUnit, no network, no AWS calls. Test: FormatDetection, GIF/APNG/WebP round-trip (generate small images in-memory with Magick.NET, save, reload, assert frame count/delay/alpha), UndoRedo 50-step cap, FrameOperations rotate/flip/resize, PaletteOptimizer color count, MaskService feather/invert, ExportOptions defaults, AwsSettings defaults + JSON round-trip (in AWS tests file — may reference AWS project but must not call AWS).

## Build rules for ALL subagents
- .NET 8 only (`net8.0-windows`), LangVersion latest, Nullable enable. No `AnimatedGif` package — Magick.NET only (note in README).
- Every .csproj must restore offline-in-principle: use well-known NuGet IDs/versions that exist (Magick.NET 13.x/14.x, MahApps.Metro 2.4.x, CommunityToolkit.Mvvm 8.x, AWSSDK.* 3.7.x / 4.x — use 3.7.900+ style versions you are confident exist; if unsure use a version range-free exact you know, e.g. Magick.NET 13.10.0, MahApps.Metro 2.4.10, CommunityToolkit.Mvvm 8.4.0, AWSSDK.BedrockRuntime 3.7.400, AWSSDK.Rekognition 3.7.400, AWSSDK.S3 3.7.400, AWSSDK.CloudFront 3.7.400, Microsoft.Extensions.Hosting 8.0.0, xunit 2.9.2).
- No hardcoded AWS credentials, keys, account IDs, bucket names, or CloudFront domains anywhere except the defaults "us-east-2" / "" / model IDs above.
- Write real code, not TODO stubs, except: VideoImporter ffmpeg-missing path (throw NotSupportedException), and AI features that need a live AWS call must still be fully wired (ViewModel -> service -> AWS SDK) — no fake local implementations.
- Do NOT edit files owned by another subagent. Do NOT edit FrameFlow.sln (coordinator owns it). Report the exact files you created at the end.
