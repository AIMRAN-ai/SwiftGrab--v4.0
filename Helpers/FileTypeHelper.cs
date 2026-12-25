using System.IO;

namespace SwiftGrab.Helpers
{
    /// <summary>
    /// Centralised file-type classification based on file extension.
    /// Reusable across ViewModels, filtering, and browser-capture logic.
    /// </summary>
    public static class FileTypeHelper
    {
        public static bool IsCompressedFile(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext is ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz";
        }

        public static bool IsDocumentFile(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".rtf";
        }

        public static bool IsMusicFile(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext is ".mp3" or ".flac" or ".wav" or ".aac" or ".ogg" or ".wma" or ".m4a";
        }

        public static bool IsProgramFile(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext is ".exe" or ".msi" or ".dmg" or ".pkg" or ".deb" or ".rpm" or ".appimage";
        }

        public static bool IsVideoFile(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext is ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".m4v";
        }

        /// <summary>
        /// Returns a human-readable category name for the given file name.
        /// </summary>
        public static string GetCategory(string fileName)
        {
            if (IsCompressedFile(fileName)) return "Compressed";
            if (IsDocumentFile(fileName)) return "Documents";
            if (IsMusicFile(fileName)) return "Music";
            if (IsProgramFile(fileName)) return "Programs";
            if (IsVideoFile(fileName)) return "Video";
            return "General";
        }

        /// <summary>
        /// Formats a byte count into a human-readable string (e.g. "1.5 GB").
        /// </summary>
        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] sizes = ["B", "KB", "MB", "GB", "TB"];
            int order = 0;
            double size = bytes;
            while (size >= 1024 && order < sizes.Length - 1) { order++; size /= 1024; }
            return $"{size:0.##} {sizes[order]}";
        }
    }
}
