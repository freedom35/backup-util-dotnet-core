using System.IO;

namespace BackupUtilityCore
{
    /// <summary>
    /// Extension methods for System.FileInfo class.
    /// </summary>
    internal static class FileInfoExt
    {
        /// <summary>
        /// Determines whether file is considered hidden (per OS).
        /// </summary>
        /// <param name="file">FileInfo to check</param>
        /// <returns>true if file is hidden</returns>
        public static bool IsHidden(this FileInfo file)
        {
            return (file.Attributes & FileAttributes.Hidden) > 0;
        }

        extension(FileInfo)
        {
            /// <summary>
            /// Determines whether file is considered hidden (per OS).
            /// </summary>
            /// <param name="path">Path of file to check</param>
            /// <returns>true if file is hidden</returns>
            public static bool IsHidden(string path)
            {
                return (File.GetAttributes(path) & FileAttributes.Hidden) > 0;
            }
        }
    }
}
