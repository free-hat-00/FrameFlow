# FrameFlow

**FrameFlow** is a Windows desktop editor for animated images — GIF, APNG and WebP.
Open an animation, step through its frames on a timeline, edit frames (crop,
resize, rotate, flip, retime), optimise the palette, and export it back out.
It also has a built-in library, S3/CloudFront sharing, and AI features powered
by AWS Bedrock (Stability AI models) and Rekognition — background removal,
upscaling, smart cutout, and auto-tagging.

Built with **C# / WPF, .NET 8** (`net8.0-windows`). Image work is done entirely
with **Magick.NET** — there is deliberately no `AnimatedGif` package (see
[Why Magick.NET only](#why-magicknet-only)).

## Solution structure

```
FrameFlow.sln
src/
  FrameFlow.Core/   AnimatedDocument model, loader/exporter, frame operations,
                    palette optimiser, undo/redo, mask service, video + image-
                    sequence importers. References Magick.NET only.
  FrameFlow.AWS/    AwsSettings, Bedrock (background removal / upscale),
                    Rekognition (labels / objects), S3, CloudFront.
                    References Core + AWS SDKs. No reference to App.
  FrameFlow.App/    WPF app (MahApps.Metro dark theme, CommunityToolkit.Mvvm),
                    MainWindow, Library / Timeline / Metadata panels,
                    AWS Settings window, playback.
tests/
  FrameFlow.Tests/  xUnit tests: format detection, GIF/APNG/WebP round-trips,
                    undo/redo cap, frame operations, palette + masks,
                    AWS settings. No network, no live AWS calls, no GUI.
aws/
  iam-policy.json   Least-privilege sample IAM policy for FrameFlow's AWS features.
docs/
  aws-setup.md      Step-by-step AWS setup (bucket, CloudFront, Bedrock access).
```

## Prerequisites

| Requirement | Notes |
|---|---|
| Windows 10 / 11 (64-bit) | FrameFlow is a Windows-only WPF app. |
| .NET 8 SDK | `net8.0-windows`; LangVersion latest, nullable enabled. |
| Visual Studio 2022 (17.8+) | With the **.NET desktop development** workload. |
| ffmpeg on PATH *(optional)* | Only needed for MP4/WebM video import. FrameFlow does **not** bundle ffmpeg — if it is missing, video import reports that clearly instead of failing silently. |
| AWS account *(optional)* | Only needed for the AI / S3 / CloudFront features. See [AWS setup](#aws-setup). |

## Build

```powershell
# From the repository root:
dotnet build FrameFlow.sln -c Release
```

## Test

```powershell
dotnet test FrameFlow.sln -c Release
```

Tests are xUnit, fast and deterministic (tiny 16×16 / 32×32 images, 2–3
frames), and make **no network calls and no live AWS calls**.

## Run

```powershell
dotnet run --project src/FrameFlow.App/FrameFlow.App.csproj -c Release
```

Or open `FrameFlow.sln` in Visual Studio 2022 and press **F5** (the
`FrameFlow.App` project is the startup project).

On first run FrameFlow creates `%APPDATA%\FrameFlow\` for its settings
(`aws-settings.json`) and recent-files list (`recent.json`, max 10 entries).
No AWS credentials are ever stored there — see below.

## Using FrameFlow

1. **Open** an animation (`File → Open`, or drag a file onto the window).
   GIF, APNG and WebP are supported.
2. **Play** it on the canvas (Space), step frame by frame (Left/Right),
   zoom (fit / 100% / 200% / custom) and pan.
3. **Edit** frames on the Timeline: reorder by drag-and-drop, duplicate,
   delete, retime. Edit → Undo/Redo (Ctrl+Z / Ctrl+Y) keeps the last
   50 snapshots.
4. **Transform** the current frame or all frames: crop, resize, rotate,
   flip. Optimise the GIF palette (colour count + dithering) before export.
5. **Export** (`File → Export` / Ctrl+E): choose GIF, APNG or WebP, quality,
   palette size, dither and matte colour. GIF export uses palette +
   dithering with 1-bit transparency via a matte colour; APNG and WebP keep
   full alpha.
6. **Import** a folder of still images as frames, or a video (MP4/WebM)
   via ffmpeg.
7. **AI tools** (needs AWS, see below): remove background, upscale 2×/4×,
   smart cutout (Rekognition finds the largest object → mask → Bedrock
   background removal), auto-tagging.
8. **Share** via S3 + CloudFront: upload the export and get a shareable URL.

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Space` | Play / pause |
| `Left` / `Right` | Step to previous / next frame |
| `Ctrl+Z` / `Ctrl+Y` | Undo / redo |
| `Ctrl+S` | Save |
| `Ctrl+E` | Export |
| `Ctrl+O` | Open |
| `Delete` | Delete selected frame |

### Supported formats

| Format | Open | Save | Notes |
|---|---|---|---|
| GIF (`.gif`) | ✅ | ✅ | Per-frame delay, loop count, 256-colour palette + dither, 1-bit transparency via matte colour |
| APNG (`.png`, `.apng`) | ✅ | ✅ | Full alpha, per-frame delay, loop count |
| WebP (`.webp`) | ✅ | ✅ | Full alpha, per-frame delay, loop count |
| Image sequence (`.png`, `.jpg`, …) | ✅ import | — | Folder of stills → frames at a chosen delay |
| Video (`.mp4`, `.webm`) | ✅ import | — | Via ffmpeg on PATH; not bundled |

## AWS setup

FrameFlow's cloud features (AI background removal / upscaling, auto-tagging,
S3 library sync and CloudFront sharing) are optional — the editor works fully
offline without them.

- **Region:** `us-east-2` (US East, Ohio) — all FrameFlow AWS calls target
  this region.
- **Project, not account:** this is a new AWS experience, so in the app and
  docs we say **project** rather than "account" where the AWS console means
  the project. The AWS SDK itself still uses the standard profile/region
  concepts.
- **Profile:** `ems` — FrameFlow loads credentials through the standard AWS
  SDK chain using profile `ems` and region `us-east-2`. Configure it once:
  - via the standard credentials file `~/.aws/credentials` (Windows:
    `%USERPROFILE%\.aws\credentials`), e.g.
    ```ini
    [ems]
    aws_access_key_id = …
    aws_secret_access_key = …
    ```
  - or via environment variables (`AWS_ACCESS_KEY_ID`,
    `AWS_SECRET_ACCESS_KEY`, `AWS_PROFILE=ems`, `AWS_REGION=us-east-2`).
- **NEVER hardcode credentials** — not in code, not in settings, not in
  `aws-settings.json`. That file holds only non-secret settings (region,
  profile, bucket, key prefix, CloudFront domain, Bedrock model IDs,
  AutoSync). If you use `aws configure`, use `aws configure --profile ems`.
- **AWS Settings screen** (in the app: `AWS → Settings`): Region, S3 bucket,
  S3 key prefix (default `frameflow/`), CloudFront domain, Bedrock model IDs
  (upscale / remove-background), and AutoSync (off by default). Settings are
  saved to `%APPDATA%\FrameFlow\aws-settings.json`.

Full step-by-step: [docs/aws-setup.md](docs/aws-setup.md).

### S3 bucket

Create a bucket in **us-east-2** (any name you like — the app stores it in
AWS Settings; the sample IAM policy uses `YOUR-BUCKET-NAME` as a placeholder).
Default key prefix is `frameflow/`. The app needs `s3:GetObject`,
`s3:PutObject`, `s3:ListBucket` and `s3:DeleteObject` scoped to that bucket
only — see [aws/iam-policy.json](aws/iam-policy.json).

### CloudFront distribution

Create a CloudFront distribution whose **origin is the S3 bucket in
us-east-2**, then paste its domain (e.g. `d111111abcdef8.cloudfront.net`)
into AWS Settings → CloudFront domain. Shareable URLs are then
`https://{CloudFrontDomain}/{key}`; without a domain the app falls back to
the direct S3 URL `https://{bucket}.s3.us-east-2.amazonaws.com/{key}`.
FrameFlow only *reads* distribution info (`GetDistribution`,
`ListDistributions`); it never creates invalidations, so the IAM policy
deliberately does **not** include `cloudfront:CreateInvalidation`.

### Bedrock model access — read this before enabling models

Enable model access in the Bedrock console in **us-east-2** for the models
FrameFlow actually uses. This is a verified finding for this project:

> **Nova Canvas and Titan Image Generator are NOT listed in us-east-2 for
> this project.** Do not look for them — FrameFlow does not use them.
> FrameFlow uses **Stability AI models in us-east-2**; enable these in
> Bedrock model access (us-east-2):
>
> | Purpose | Inference-profile ID (enter exactly this) |
> |---|---|
> | Remove background | `us.stability.stable-image-remove-background-v1:0` |
> | Upscale (creative, default) | `us.stability.stable-creative-upscale-v1:0` |
> | Upscale (conservative) | `us.stability.stable-conservative-upscale-v1:0` |
> | Upscale (fast) | `us.stability.stable-fast-upscale-v1:0` |
> | Inpaint / smart cutout | `us.stability.stable-image-inpaint-v1:0` |
>
> Enter the `us.stability.*` inference-profile IDs, NOT the `stability.*`
> foundation-model IDs — Bedrock in us-east-2 rejects foundation-model IDs
> with "on-demand throughput isn't supported".

Bedrock calls go through Bedrock Runtime `InvokeModel` (PNG in / PNG out),
with 3 retries and exponential backoff on throttling. Rekognition is used
for `DetectLabels` (smart cutout uses the largest detected object's
bounding box as the mask region); IAM needs only
`rekognition:DetectLabels` — there is no `DetectObjects` action.

### IAM permissions

Attach the least-privilege policy in [aws/iam-policy.json](aws/iam-policy.json)
to the IAM user/role behind the `ems` profile. **Replace
`YOUR-BUCKET-NAME` with your real bucket name first.** It grants:

- `bedrock:InvokeModel` — Stability models in us-east-2 only (foundation-model
  and inference-profile ARNs).
- `rekognition:DetectLabels` (only this — `rekognition:DetectObjects` does
  not exist).
- `s3:GetObject`, `s3:PutObject`, `s3:ListBucket`, `s3:DeleteObject`,
  `s3:GetBucketLocation` — scoped to your bucket only.
- `cloudfront:GetDistribution`, `cloudfront:ListDistributions` (read-only).
- No `cloudfront:CreateInvalidation` — the app never invalidates.

## Why Magick.NET only

FrameFlow uses **Magick.NET-Q16-AnyCPU** as its single image library and
deliberately does **not** use the `AnimatedGif` package (or any second GIF
library):

- One library handles **all three formats** (GIF, APNG, WebP) for both
  loading (`MagickImageCollection`, preserving per-frame delay and alpha)
  and saving, so frame handling, colour quantisation and masking behave
  identically everywhere.
- GIF export needs palette + dithering + matte-colour transparency, which
  Magick.NET exposes directly; a second package would only add a second
  code path and a second set of edge cases for the same file.
- Fewer dependencies = fewer native binaries to ship and fewer version
  conflicts in a WPF app.

## Troubleshooting

| Problem | Fix |
|---|---|
| Video import says ffmpeg is missing | Install ffmpeg and put it on `PATH`, then retry. FrameFlow never bundles it. |
| AWS features fail with access errors | Check the `ems` profile exists (`~/.aws/credentials`), the region is `us-east-2`, Bedrock model access is enabled for the Stability models above, and the IAM policy in `aws/iam-policy.json` is attached (with your real bucket name). |
| Bedrock says a model is not available | Confirm you are in **us-east-2** — Nova Canvas / Titan Image Generator are not listed there for this project; use the Stability model IDs. |
| GIF export looks banded | Raise the palette size (up to 256) or change the dither setting in Export. |
| App can't find S3 bucket | Check AWS Settings → S3 bucket name and that the bucket is in us-east-2. |

## License

Private project — not licensed for redistribution.
