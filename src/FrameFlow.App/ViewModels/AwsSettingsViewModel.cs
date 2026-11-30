using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrameFlow.AWS;

namespace FrameFlow.App.ViewModels;

/// <summary>
/// AWS Settings dialog ViewModel. Edits a copy of AwsSettings; Save writes
/// %APPDATA%\FrameFlow\aws-settings.json. Credentials are never stored here —
/// AWS SDK resolution uses the configured profile (default "ems") via the SDK
/// chain, never a key typed into this app.
/// </summary>
public partial class AwsSettingsViewModel : ObservableObject
{
    private readonly AwsSettings _liveSettings;

    public AwsSettingsViewModel(AwsSettings settings)
    {
        _liveSettings = settings;
        Region = settings.Region;
        Profile = settings.Profile;
        S3Bucket = settings.S3Bucket;
        S3KeyPrefix = settings.S3KeyPrefix;
        CloudFrontDomain = settings.CloudFrontDomain;
        UpscaleModelId = settings.UpscaleModelId;
        RemoveBackgroundModelId = settings.RemoveBackgroundModelId;
        AutoSyncEnabled = settings.AutoSyncEnabled;
        LibraryFolder = settings.LibraryFolder;
    }

    [ObservableProperty] private string _region = "us-east-2";
    [ObservableProperty] private string _profile = "ems";
    [ObservableProperty] private string _s3Bucket = "";
    [ObservableProperty] private string _s3KeyPrefix = "frameflow/";
    [ObservableProperty] private string _cloudFrontDomain = "";
    [ObservableProperty] private string _upscaleModelId = "";
    [ObservableProperty] private string _removeBackgroundModelId = "";
    [ObservableProperty] private bool _autoSyncEnabled;
    [ObservableProperty] private string _libraryFolder = "";

    public List<string> Regions { get; } = new() { "us-east-2", "us-east-1", "us-west-2", "eu-west-1" };

    /// <summary>Set by the window when the user confirms; MainWindow reloads the live settings.</summary>
    public bool Saved { get; private set; }

    /// <summary>Set by the window so it can close itself after Save/Cancel.</summary>
    public Action? RequestClose { get; set; }

    [RelayCommand]
    private void BrowseLibraryFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose library folder",
            InitialDirectory = string.IsNullOrWhiteSpace(LibraryFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
                : LibraryFolder,
        };
        if (dialog.ShowDialog() == true)
            LibraryFolder = dialog.FolderName;
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Region))
        {
            MessageBox.Show("Region is required.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(UpscaleModelId) || string.IsNullOrWhiteSpace(RemoveBackgroundModelId))
        {
            MessageBox.Show("Both Bedrock model IDs are required.", "Validation",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _liveSettings.Region = Region.Trim();
        _liveSettings.Profile = Profile.Trim();
        _liveSettings.S3Bucket = S3Bucket.Trim();
        _liveSettings.S3KeyPrefix = S3KeyPrefix.Trim();
        _liveSettings.CloudFrontDomain = CloudFrontDomain.Trim();
        _liveSettings.UpscaleModelId = UpscaleModelId.Trim();
        _liveSettings.RemoveBackgroundModelId = RemoveBackgroundModelId.Trim();
        _liveSettings.AutoSyncEnabled = AutoSyncEnabled;
        _liveSettings.LibraryFolder = LibraryFolder.Trim();
        App.SaveAwsSettings(_liveSettings);
        Saved = true;
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke();

    [RelayCommand]
    private void ResetDefaults()
    {
        var defaults = new AwsSettings();
        Region = defaults.Region;
        Profile = defaults.Profile;
        S3Bucket = defaults.S3Bucket;
        S3KeyPrefix = defaults.S3KeyPrefix;
        CloudFrontDomain = defaults.CloudFrontDomain;
        UpscaleModelId = defaults.UpscaleModelId;
        RemoveBackgroundModelId = defaults.RemoveBackgroundModelId;
        AutoSyncEnabled = defaults.AutoSyncEnabled;
        LibraryFolder = defaults.LibraryFolder;
    }
}
