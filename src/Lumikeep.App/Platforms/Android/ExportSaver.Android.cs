using Android.Content;
using Android.OS;
using Android.Provider;

namespace Lumikeep.App.Services;

public static partial class ExportSaver
{
    /// <summary>Saves into Pictures/Lumikeep through MediaStore (no storage permission needed on Android 10+).</summary>
    public static async partial Task<string> SaveAsync(byte[] bytes, string fileName, string mimeType)
    {
        var context = Platform.AppContext;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(MediaStore.IMediaColumns.MimeType, mimeType);
            values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryPictures + "/Lumikeep");
            values.Put(MediaStore.IMediaColumns.IsPending, 1);
            var resolver = context.ContentResolver!;
            var uri = resolver.Insert(MediaStore.Images.Media.ExternalContentUri!, values) ?? throw new IOException("Could not create the gallery entry.");
            await using (var stream = resolver.OpenOutputStream(uri) ?? throw new IOException("Could not open the gallery entry."))
                await stream.WriteAsync(bytes);
            values.Clear();
            values.Put(MediaStore.IMediaColumns.IsPending, 0);
            resolver.Update(uri, values, null, null);
            return fileName;
        }
        // Android 7–9: app-specific pictures folder (no permission required).
        var dir = context.GetExternalFilesDir(Android.OS.Environment.DirectoryPictures)!.AbsolutePath;
        await File.WriteAllBytesAsync(Path.Combine(dir, fileName), bytes);
        return fileName;
    }
}
