using System;
using System.IO;
using System.Linq;

namespace BackupUtilityCore
{
    /// <summary>
    /// Extension methods for System.DirectoryInfo class.
    /// </summary>
    internal static class DirectoryInfoExt
    {
        /// <summary>
        /// Determines whether directory is considered hidden (per OS).
        /// </summary>
        /// <param name="directory">DirectoryInfo to check</param>
        /// <returns>true if directory is hidden</returns>
        public static bool IsHidden(this DirectoryInfo directory)
        {
            return (directory.Attributes & FileAttributes.Hidden) > 0;
        }

        /// <summary>
        /// Gets the actual casing of a directory path.
        /// </summary>
        /// <param name="directory">DirectoryInfo to get actual casing for</param>
        /// <returns>Actual casing of the directory path</returns>
        public static string GetActualCasingOfPath(this DirectoryInfo directory)
        {
            return GetExactDirectoryInfo(directory).FullName;
        }

        private static readonly EnumerationOptions getDirOptions = new()
        {
            IgnoreInaccessible = true
        };

        private static DirectoryInfo GetExactDirectoryInfo(DirectoryInfo dir)
        {
            if (dir.Parent == null)
            {
                return OperatingSystem.IsWindows()
                    ? new DirectoryInfo(dir.FullName.ToUpperInvariant())
                    : dir;
            }

            // Resolve the casing for parent directory first
            DirectoryInfo exactParent = GetExactDirectoryInfo(dir.Parent);

            if (!exactParent.Exists)
            {
                return new DirectoryInfo(Path.Combine(exactParent.FullName, dir.Name));
            }

            DirectoryInfo[] candidates = exactParent.GetDirectories("*", getDirOptions);

            // Prefer an exact case-sensitive match first (protects case-sensitive macOS/Linux volumes)
            DirectoryInfo? match = candidates.FirstOrDefault(d => d.Name.Equals(dir.Name, StringComparison.Ordinal))
                // Otherwise, fall back to case-insensitive match (handles mismatched input casing)
                ?? candidates.FirstOrDefault(d => d.Name.Equals(dir.Name, StringComparison.OrdinalIgnoreCase));

            return match ?? new DirectoryInfo(Path.Combine(exactParent.FullName, dir.Name));
        }
    }
}
