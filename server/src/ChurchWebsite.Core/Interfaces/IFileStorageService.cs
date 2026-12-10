namespace ChurchWebsite.Core.Interfaces;

public interface IFileStorageService
{
    Task<string> SaveAudioFileAsync(Stream fileStream, string fileName, CancellationToken ct = default);
    Task DeleteAudioFileAsync(string filePath, CancellationToken ct = default);
    string GetPublicUrl(string filePath);

    Task<string> SaveImageFileAsync(Stream fileStream, string fileName, CancellationToken ct = default);
    Task DeleteImageFileAsync(string filePath, CancellationToken ct = default);
    string GetImagePublicUrl(string filePath);
    bool ImageFileExists(string filePath);

    Task<string> SaveTranscriptFileAsync(Stream fileStream, string fileName, CancellationToken ct = default);
    Task DeleteTranscriptFileAsync(string filePath, CancellationToken ct = default);
    string GetTranscriptPublicUrl(string filePath);
    Task<string?> ReadTranscriptFileAsync(string filePath, CancellationToken ct = default);
}
