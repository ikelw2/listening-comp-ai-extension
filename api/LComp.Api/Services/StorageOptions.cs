namespace LComp.Api.Services;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Folder that holds passage files. Relative paths resolve against the content root.
    /// </summary>
    public string Root { get; set; } = "App_Data/passages";

    /// <summary>Upper bound for an uploaded recording, in bytes.</summary>
    public long MaxAudioBytes { get; set; } = 50 * 1024 * 1024;
}
