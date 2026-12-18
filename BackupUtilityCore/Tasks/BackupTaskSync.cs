using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BackupUtilityCore.Tasks
{
    /// <summary>
    /// Backup task for syncing target directory with source directories.
    /// </summary>
    public sealed class BackupTaskSync : BackupTaskBase
    {
        protected override BackupType BackupType => BackupType.Sync;

        /// <summary>
        /// Syncs target directory with source directories.
        /// </summary>
        /// <returns>Number of new files backed up</returns>
        protected override int PerformBackup()
        {
            return SyncDirectoryTo(BackupSettings.TargetDirectory);
        }

        private int SyncDirectoryTo(string targetDir)
        {
            AddToLog("TARGET", targetDir);

            DirectoryInfo targetDirInfo = new(targetDir);

            // Check to create target directory
            if (!targetDirInfo.Exists)
            {
                targetDirInfo.Create();
            }

            int backupCount = 0;

            // Sync each source directory
            foreach (string sourceDir in BackupSettings.SourceDirectories)
            {
                AddToLog("SOURCE", sourceDir);

                string targetDirForSource = GetTargetDirForSourceDir(sourceDir, targetDir);

                backupCount += SyncDirectories(sourceDir, targetDirForSource);
            }

            return backupCount;
        }

        /// <summary>
        /// Remove directories/files from target that are not in source,
        /// then copies in new/updated files.
        /// </summary>
        private int SyncDirectories(string sourceDir, string targetDir)
        {
            DirectoryInfo sourceDirInfo = new(sourceDir);
            DirectoryInfo targetDirInfo = new(targetDir);

            // Get qualifying files only
            var sourceFiles = Directory.EnumerateFiles(sourceDirInfo.FullName, "*.*", SearchOption.TopDirectoryOnly).Where(f => !BackupSettings.IsFileTypeExcluded(f));

            // Check if previous backup taken place
            if (targetDirInfo.Exists)
            {
                //////////////////////////////////////////////////////
                // Remove directories from target not in source
                // (Remove before copying new files to free up space)
                //////////////////////////////////////////////////////
                DeleteSourceDirectoriesFromTarget(sourceDirInfo, targetDirInfo);

                //////////////////////////////////////////////////////
                // Remove files from target not in source
                // (Remove before copying new files to free up space)
                //////////////////////////////////////////////////////                
                DeleteSourceFilesFromTarget(sourceFiles, targetDirInfo);
            }

            // Check whether hidden files should be backed up
            // (Files within a hidden directory are also considered hidden)
            if (BackupSettings.IgnoreHiddenFiles && sourceDirInfo.IsHidden())
            {
                return 0;
            }

            //////////////////////////////////////////////////////
            // Copy files from source not in target
            // (Or replace old files)
            //////////////////////////////////////////////////////
            int backupCount = CopyFiles(sourceFiles, targetDir);

            /////////////////////////////////////////////
            // Sync sub directories
            /////////////////////////////////////////////
            foreach (DirectoryInfo subDirInfo in sourceDirInfo.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Where(d => !BackupSettings.IsDirectoryExcluded(d.Name)))
            {
                // Get sub-directories
                string subSourceDir = Path.Combine(sourceDir, subDirInfo.Name);
                string subTargetDir = Path.Combine(targetDir, subDirInfo.Name);

                // Recursive call
                backupCount += SyncDirectories(subSourceDir, subTargetDir);
            }

            return backupCount;
        }

        /// <summary>
        /// Deletes any directories in the target directory that are not in the source directory.
        /// </summary>
        private void DeleteSourceDirectoriesFromTarget(DirectoryInfo sourceDirInfo, DirectoryInfo targetDirInfo)
        {
            // Get any source directories in config that are sub directories of the current source dir (and would override the exclusion check)
            var directoryOverrides = BackupSettings.SourceDirectories.Where(s =>
                // Quick check to see if source dir is a sub directory of the current source dir
                s.Length > sourceDirInfo.FullName.Length

                && s.StartsWith(sourceDirInfo.FullName, StringComparison.OrdinalIgnoreCase)
            );

            // Get source directories that are included in sync
            var sourceDirectoriesToSync = sourceDirInfo.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Where(d => 

                (!BackupSettings.IsDirectoryExcluded(d.Name) || directoryOverrides.Any(s => s.StartsWith(d.FullName, StringComparison.OrdinalIgnoreCase)))

                && (!BackupSettings.IgnoreHiddenFiles || !d.IsHidden())
                );

            // Get current source sub directories
            DirectoryInfo[] sourceDirectories = [.. sourceDirectoriesToSync];

            // Get current target sub directories
            DirectoryInfo[] targetDirectories = [.. targetDirInfo.EnumerateDirectories("*", SearchOption.TopDirectoryOnly)];

            // Need to check for directories that exist in target but not in source
            foreach (DirectoryInfo target in targetDirectories)
            {
                // Only sub-dir name will match (ignore case), full paths are from different locations
                bool remove = !sourceDirectories.Any(source => string.Compare(source.Name, target.Name, true) == 0);

                if (remove)
                {
                    DeleteDirectory(target);
                }
            }
        }

        /// <summary>
        /// Deletes any target files that are not listed in the source array.
        /// </summary>
        private void DeleteSourceFilesFromTarget(IEnumerable<string> sourceFiles, DirectoryInfo targetDirInfo)
        {
            // Gets source files per config rules
            var filesToSync = sourceFiles.Where(f => !BackupSettings.IsFileTypeExcluded(f) && (!BackupSettings.IgnoreHiddenFiles || !FileInfo.IsHidden(f)));

            // Get file names without directory for comparison
            string[] sourceFileNames = [.. filesToSync.Select(f => Path.GetFileName(f))];

            // Get full paths to target (maintain case, UNIX names can be case sensitive.)
            string[] targetFiles = [.. Directory.EnumerateFiles(targetDirInfo.FullName, "*.*", SearchOption.TopDirectoryOnly)];

            // Need to check for files that exist in target but not in source
            foreach (string file in targetFiles)
            {
                // Compare names as lowercase
                string nameOnly = Path.GetFileName(file);

                // Only name will match, full paths are from different locations
                bool remove = !sourceFileNames.Contains(nameOnly);

                if (remove)
                {
                    // Delete using full path
                    DeleteFile(file);
                }
            }
        }
    }
}
