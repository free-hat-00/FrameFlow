# FrameFlow — AWS setup

Optional setup for FrameFlow's cloud features: AI background removal /
upscaling (Bedrock, Stability AI), auto-tagging and smart cutout
(Rekognition), and S3 library sync + CloudFront sharing. The editor works
fully offline without any of this.

Region for everything below: **`us-east-2`** (US East, Ohio).
Profile: **`ems`**. This is a new AWS experience — we say **project** rather
than "account" where the console means the project.

## 1. Credentials (profile `ems`)

FrameFlow never stores credentials itself. Use the standard AWS chain —
credentials file or environment variables:

**Credentials file** — `~/.aws/credentials` (Windows:
`%USERPROFILE%\.aws\credentials`):

```ini
[ems]
aws_access_key_id = …
aws_secret_access_key = …
```

Or run `aws configure --profile ems` once, or set environment variables
(`AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_PROFILE=ems`,
`AWS_REGION=us-east-2`).

**Never hardcode credentials** in code, settings, or `aws-settings.json`.
That file holds only non-secret settings (region, profile, bucket, key
prefix, CloudFront domain, Bedrock model IDs, AutoSync).

## 2. IAM policy

Attach the least-privilege policy in [../aws/iam-policy.json](../aws/iam-policy.json)
to the IAM user/role behind the `ems` profile. **Replace
`YOUR-BUCKET-NAME` with your real bucket name first** (in both the
`arn:aws:s3:::YOUR-BUCKET-NAME` and `arn:aws:s3:::YOUR-BUCKET-NAME/*`
resources).

It grants:

- `bedrock:InvokeModel` — Stability models in us-east-2 only (foundation-model
  and inference-profile ARNs).
- `rekognition:DetectLabels` (only this — `rekognition:DetectObjects` does
  not exist).
- `s3:GetObject`, `s3:PutObject`, `s3:ListBucket`, `s3:DeleteObject`,
  `s3:GetBucketLocation` — scoped to your bucket only.
- `cloudfront:GetDistribution`, `cloudfront:ListDistributions` (read-only).

It deliberately does **not** include `cloudfront:CreateInvalidation` —
FrameFlow never invalidates a distribution (per CONTRACTS.md, the
CloudFront service only builds shareable URLs and reads distribution info).

## 3. S3 bucket

1. In the S3 console (region **us-east-2**), create a bucket. Any name —
   the app stores it in AWS Settings, so it does not need to match anything
   in the code.
2. Leave Block Public Access **on** unless you have a reason to change it;
   sharing goes through CloudFront, not public S3 URLs.
3. In FrameFlow, open **AWS → Settings** and set **S3 bucket** to the bucket
   name. **S3 key prefix** defaults to `frameflow/` — uploads land under
   that prefix.

## 4. CloudFront distribution

1. In the CloudFront console, create a distribution with **origin = your S3
   bucket in us-east-2**. (Use the S3 origin / origin access control flow
   the console offers; the bucket stays non-public.)
2. Copy the distribution domain name, e.g. `d111111abcdef8.cloudfront.net`.
3. In FrameFlow, **AWS → Settings → CloudFront domain**, paste that domain.
4. Shareable URLs are then `https://{CloudFrontDomain}/{key}`. If no domain
   is set, the app falls back to the direct S3 URL
   `https://{bucket}.s3.us-east-2.amazonaws.com/{key}`.

## 5. Bedrock model access — Stability models only

1. In the Bedrock console, switch to **us-east-2**.
2. Open **Model access** and enable access for the Stability AI models
   FrameFlow uses:

   | Purpose | Inference-profile ID (enter exactly this in AWS Settings) |
   |---|---|
   | Remove background | `us.stability.stable-image-remove-background-v1:0` |
   | Upscale (creative, default) | `us.stability.stable-creative-upscale-v1:0` |
   | Upscale (conservative) | `us.stability.stable-conservative-upscale-v1:0` |
   | Upscale (fast) | `us.stability.stable-fast-upscale-v1:0` |
   | Inpaint / smart cutout | `us.stability.stable-image-inpaint-v1:0` |

   Enter the `us.stability.*` inference-profile IDs, NOT the `stability.*`
   foundation-model IDs — Bedrock in us-east-2 rejects foundation-model IDs
   with "on-demand throughput isn't supported".

3. **Verified finding for this project: Nova Canvas and Titan Image
   Generator are NOT listed in us-east-2.** Do not look for them and do
   not enable them — FrameFlow does not use them. If Bedrock reports a
   model as unavailable, first confirm you are in us-east-2 and that the
   Stability model IDs above are the ones enabled.

Bedrock calls use Bedrock Runtime `InvokeModel` (PNG in / PNG out) with
3 retries and exponential backoff on throttling.

## 6. Rekognition

No separate enablement step — `DetectLabels` works once the IAM policy
(step 2) is attached. Smart cutout uses `DetectLabels` object instances,
takes the largest detected object bounding box as the mask region, then
runs Bedrock background removal.

## 7. App settings

In FrameFlow, **AWS → Settings**:

| Setting | Value |
|---|---|
| Region | `us-east-2` |
| Profile | `ems` |
| S3 bucket | Your bucket from step 3 |
| S3 key prefix | `frameflow/` (default) |
| CloudFront domain | Your distribution domain from step 4 (or blank) |
| Bedrock model IDs | The Stability IDs from step 5 (defaults are already correct) |
| AutoSync | Off by default — turn on only if you want library uploads to sync automatically |

Settings are saved to `%APPDATA%\FrameFlow\aws-settings.json` (no
credentials in that file, ever).

## Troubleshooting

| Problem | Fix |
|---|---|
| Access denied on any AWS call | Check the `ems` profile exists, the region is `us-east-2`, and the IAM policy is attached with your real bucket name substituted. |
| Bedrock: model not available / access denied | Confirm you are in **us-east-2** and the Stability models above are enabled under Model access. Nova Canvas / Titan Image Generator are not listed there for this project. |
| S3 upload fails | Check the bucket name in AWS Settings and that the bucket is in us-east-2. |
| Share link 403s | The CloudFront origin access for the bucket is misconfigured — re-check the distribution's origin settings in the CloudFront console. |
