namespace Lumikeep.App.Services;

public static partial class ExportSaver
{
    /// <summary>Saves into Pictures\Lumikeep.</summary>
    public static async partial Task<string> SaveAsync(byte[] bytes, string fileName, string mimeType)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Lumikeep");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, fileName), bytes);
        return fileName;
    }
}
