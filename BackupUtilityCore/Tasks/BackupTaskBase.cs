using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BackupUtilityCore.Tasks
{
    /// <summary>
    /// Base class for backup task.
    /// </summary>
    public abstract class BackupTaskBase
    {
        #region Members

        private readonly List<BackupErrorInfo> backupCopyErrors = [];

        #endregion

        #region Delegates / Events

        public delegate void MessageDelegate(object sender, MessageEventArgs e);
        public event MessageDelegate? Log;

        #endregion

        #region Properties

        /// <summary>
        /// Type of backup.
        /// </summary>
        protected abstract BackupType BackupType
        {
            get;
        }

        /// <summary>
        /// Settings associated with backup task.
        /// </summary>
        protected BackupSettings BackupSettings
        {
            get;
            set;
        } = new BackupSettings();

        /// <summary>
        /// Determines whether an error occurred during backup task.
        /// </summary>
        public bool CompletedWithoutError
        {
            get => backupCopyErrors.Count == 0;
        }

        /// <summary>
        /// Determines whether retry is enabled (if initial backup fails).
        /// </summary>
        public bool RetryEnabled
        {
            get;
            set;
        } = true;

        /// <summary>
        /// Determines the minimum wait time from when file was last written before backing up.
        /// Value in milliseconds.
        /// </summary>
        public int MinFileWriteWaitTime
        {
            get;
            set;
        } = 500;

        #endregion

        /// <summary>
        /// Perform backup based on sub-class logic.
        /// (Pure/Abstract - must override)
        /// </summary>
        /// <returns></returns>
        protected abstract int PerformBackup();

        /// <summary>
        /// Executes backup using specified settings.
        /// </summary>
        /// <param name="backupSettings">Settings to use for backup.</param>
        /// <returns>Number of files backed up</returns>
        public int Run(BackupSettings backupSettings)
        {
            // Checks before running backup
            CheckSettings(backupSettings);

            // Update property value
            BackupSettings = backupSettings;

            AddToLog($"Running backup ({BackupType.ToString().ToUpper()})...");

            // Ensure reset
            backupCopyErrors.Clear();

            // Run sub-class logic
            int backupCount = PerformBackup();

            // Retry errors if possible (depends on issue)
            if (RetryEnabled)
            {
                backupCount += RetryCopyErrors();
            }

            // Log any files that couldn't be backed-up (or failed retry)
            foreach (IGrouping<BackupResult, BackupErrorInfo> retryGroup in backupCopyErrors.GroupBy(e => e.Result))
            {
                AddToLog($"Unable to backup ({retryGroup.Key.GetDescription()}):");

                foreach (BackupErrorInfo retryError in retryGroup)
                {
                    AddToLog(string.Empty, retryError.SourceFile);
                }
            }

            AddToLog("COMPLETE", $"Backed up {backupCount} new files");

            return backupCount;
        }

        /// <summary>
        /// Throws exception if settings check fails.
        /// </summary>
        private void CheckSettings(BackupSettings backupSettings)
        {
            ArgumentNullException.ThrowIfNull(backupSettings);

            if (Enum.IsDefined(backupSettings.BackupType) && backupSettings.BackupType != BackupType)
            {
                // Something not right
                throw new ArgumentException($"Backup type in settings ({backupSettings.BackupType}) does not match backup task type ({BackupType})");
            }

            // Verify all sources exist before proceeding - maybe typo in config
            for (int i = 0; i < backupSettings.SourceDirectories.Length; i++)
            {
                var dir = new DirectoryInfo(backupSettings.SourceDirectories[i]);

                if (!dir.Exists)
                {
                    throw new DirectoryNotFoundException($"Source directory does not exist: {dir.FullName}");
                }

                // Update source directory names to actual casing (not value in config)
                // as this value is used when creating target directory structure
                backupSettings.SourceDirectories[i] = dir.GetActualCasingOfPath();
            }
        }

        /// <summary>
        /// Raises logging event.
        /// </summary>
        protected void AddToLog(string message)
        {
            AddToLog(message, string.Empty);
        }

        /// <summary>
        /// Raises logging event.
        /// </summary>
        protected void AddToLog(Exception ex)
        {
            AddToLog("ERROR", ex.Message);
        }

        /// <summary>
        /// Raises logging event.
        /// </summary>
        protected void AddToLog(string message, string arg)
        {
            // Check event handled
            Log?.Invoke(this, new MessageEventArgs(message, arg));
        }

        /// <summary>
        /// Copies source files to target directory.
        /// </summary>
        /// <param name="sourceFiles">File paths to copy</param>
        /// <param name="targetDir">Target directory where to copy files</param>
        /// <returns>Number of files copied</returns>
        protected int CopyFiles(IEnumerable<string> sourceFiles, string targetDir)
        {
            int backupCount = 0;

            // Reset error count between each directory
            int errorCount = 0;

            // Copy each file
            foreach (string file in sourceFiles)
            {
                BackupResult result = CopyFile(file, targetDir);

                switch (result)
                {
                    case BackupResult.OK:
                        // Keep track of (new) files backed up
                        backupCount++;

                        // Reset error count on successful copy
                        errorCount = 0;
                        break;

                    case BackupResult.AlreadyBackedUp:
                    case BackupResult.Ineligible:
                        // Do nothing
                        break;

                    default:
                        // Add file to list for retry
                        backupCopyErrors.Add(new BackupErrorInfo(result, file, targetDir));

                        // Abort on high error count (in a row)
                        if (++errorCount > 3)
                        {
                            throw new Exception("Backup aborted due to excessive errors");
                        }

                        break;
                }
            }

            return backupCount;
        }

        /// <summary>
        /// Copies file to target directory.
        /// </summary>
        /// <param name="filename">Name of file to back up</param>
        /// <param name="targetDir">Target directory where backup is to take place</param>
        /// <returns>Result of backup attempt</returns>
        protected BackupResult CopyFile(string filename, string targetDir)
        {
            BackupResult result;

            FileInfo sourceFileInfo = new(filename);

            // Check whether file eligible
            if (BackupSettings.IgnoreHiddenFiles && sourceFileInfo.IsHidden())
            {
                result = BackupResult.Ineligible;
            }
            else if ((DateTime.UtcNow - sourceFileInfo.LastWriteTimeUtc).TotalMilliseconds < MinFileWriteWaitTime)
            {
                result = BackupResult.WriteInProgress;
            }
            else
            {
                string targetPath = Path.Combine(targetDir, sourceFileInfo.Name);

                FileInfo targetFileInfo = new(targetPath);

                // Check whether file previously backed up (and not changed)
                if (targetFileInfo.Exists && targetFileInfo.Length == sourceFileInfo.Length && targetFileInfo.LastWriteTimeUtc.Equals(sourceFileInfo.LastWriteTimeUtc))
                {
                    result = BackupResult.AlreadyBackedUp;
                }
                else
                {
                    AddToLog("COPYING", sourceFileInfo.FullName);

                    try
                    {
                        // Check target directory
                        if (targetFileInfo.Directory != null && !targetFileInfo.Directory.Exists)
                        {
                            targetFileInfo.Directory.Create();

                            // Preserve source directory attributes (hidden etc.)
                            targetFileInfo.Directory.Attributes = sourceFileInfo.Directory!.Attributes;
                        }
                        else if (targetFileInfo.Exists && targetFileInfo.IsReadOnly)
                        {
                            // Modify attributes - ensure can overwrite it.
                            targetFileInfo.Attributes &= ~FileAttributes.ReadOnly;
                        }

                        // Backup file
                        FileInfo copyFileInfo = sourceFileInfo.CopyTo(targetFileInfo.FullName, true);

                        // Preserve original attributes
                        // (Last write time automatically preserved by CopyTo, but need to set others manually)
                        copyFileInfo.Attributes = sourceFileInfo.Attributes;
                        copyFileInfo.CreationTimeUtc = sourceFileInfo.CreationTimeUtc;

                        // Confirm backed up
                        result = BackupResult.OK;
                    }
                    catch (PathTooLongException pe)
                    {
                        AddToLog(pe);

                        // Max length will vary by OS and environment settings.
                        result = BackupResult.PathTooLong;
                    }
                    catch (IOException ie)
                    {
                        AddToLog(ie);

                        // File may be locked or in-use by another process
                        result = BackupResult.UnableToAccess;
                    }
                    catch (UnauthorizedAccessException ue)
                    {
                        AddToLog(ue);

                        // Access denied, possible rights access
                        result = BackupResult.UnauthorizedAccess;
                    }
                    catch (Exception ex)
                    {
                        AddToLog(ex);

                        // Unexpected error, catch so can continue
                        result = BackupResult.Exception;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Deletes file, even if read-only.
        /// </summary>
        protected void DeleteFile(string filename)
        {
            FileInfo fileInfo = new(filename);

            if (fileInfo.Exists)
            {
                AddToLog($"DELETING", fileInfo.FullName);

                try
                {
                    // Make sure file is not read-only before we delete it.
                    fileInfo.Attributes = FileAttributes.Normal;
                    fileInfo.Delete();
                }
                catch (UnauthorizedAccessException ue)
                {
                    AddToLog(ue);
                }
                catch (IOException ie)
                {
                    AddToLog(ie);
                }
            }
        }

        /// <summary>
        /// Deletes directory, even if flagged as read-only.
        /// </summary>
        protected void DeleteDirectory(DirectoryInfo directoryInfo)
        {
            AddToLog($"DELETING", directoryInfo.FullName);

            // Remove read-only from sub directories
            RemoveReadOnlyAttributes(directoryInfo.GetDirectories());

            // Remove from root
            RemoveReadOnlyFromDirectory(directoryInfo);

            try
            {
                // Delete recursively
                directoryInfo.Delete(true);
            }
            catch (UnauthorizedAccessException ue)
            {
                AddToLog(ue);
            }
            catch (IOException ie)
            {
                AddToLog(ie);
            }
        }

        /// <summary>
        /// Removes read-only attribute from directories and their sub-directories. 
        /// </summary>
        private static void RemoveReadOnlyAttributes(IEnumerable<DirectoryInfo> directories)
        {
            foreach (DirectoryInfo di in directories)
            {
                RemoveReadOnlyFromDirectory(di);

                // Recursive - remove from sub dirs too
                RemoveReadOnlyAttributes(di.EnumerateDirectories());
            }
        }

        /// <summary>
        /// Removes read-only attribute from directory.
        /// (Also removed from files in directory)
        /// </summary>
        private static void RemoveReadOnlyFromDirectory(DirectoryInfo di)
        {
            // Ensure not read-only so can be deleted 
            di.Attributes = FileAttributes.Normal;

            // Remove from files too
            foreach (FileInfo fi in di.EnumerateFiles())
            {
                fi.Attributes = FileAttributes.Normal;
            }
        }

        /// <summary>
        /// Will re-attempt to backup files that failed during original backup.
        /// (Retry depends on reason they failed)
        /// </summary>
        /// <returns>Number of files successfully backed-up by retry</returns>
        private int RetryCopyErrors()
        {
            int backupCount = 0;

            // Get the errors that can be retried
            List<BackupErrorInfo> retryErrors = [.. backupCopyErrors.Where(err => err.Result.CanBeRetried())];

            if (retryErrors.Count > 0)
            {
                AddToLog("Re-attempting errors...");

                // Times in milliseconds
                const int MaxRetryTime = 3000;
                const int RetryInterval = 500;

                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                
                // Retry while still files remaining, but eventually time-out
                while (retryErrors.Count > 0 && sw.ElapsedMilliseconds < MaxRetryTime)
                {
                    // File likely in-use, wait before re-attempt
                    Thread.Sleep(RetryInterval);

                    // Retry certain errors, check if files finished writing
                    for (int i = 0; i < retryErrors.Count; i++)
                    {
                        BackupErrorInfo errorInfo = retryErrors[i];

                        // Retry backup - result/error may have changed
                        errorInfo.Result = CopyFile(errorInfo.SourceFile, errorInfo.TargetDir);

                        // Success, increment count
                        if (errorInfo.Result == BackupResult.OK)
                        {
                            backupCount++;
                        }

                        // Check new result can still be retried
                        if (!errorInfo.Result.CanBeRetried())
                        {
                            retryErrors.RemoveAt(i--);
                        }

                        // If no longer an error, remove from master list
                        if (!errorInfo.Result.IsError())
                        {
                            backupCopyErrors.Remove(errorInfo);
                        }
                    }
                }

                sw.Stop();
            }

            return backupCount;
        }

        /// <summary>
        /// Gets the equivalent target directory for a source directory.
        /// </summary>
        /// <param name="sourceDir">Name of source directory</param>
        /// <param name="targetDir">Name of target directory</param>
        /// <returns>Full path of target directory</returns>
        protected static string GetTargetDirForSourceDir(string sourceDir, string targetDir)
        {
            // Remove common root path between source and target
            string subDir = GetSourceSubDir(sourceDir, targetDir);

            // Append source sub-dir to target
            return Path.Combine(targetDir, subDir);
        }

        /// <summary>
        /// Gets the directory name where the source starts.
        /// </summary>
        /// <param name="sourceDir">Name of source directory</param>
        /// <param name="targetDir">Name of target directory</param>
        /// <returns>Part of source directory where source/target directories differ</returns>
        protected static string GetSourceSubDir(string sourceDir, string targetDir)
        {
            // Ensure stay within array bounds
            int maxLen = Math.Min(sourceDir.Length, targetDir.Length);

            // Don't return index at root
            int i = Path.GetPathRoot(sourceDir)?.Length ?? 0;

            // Find first char where directories differ
            for (; i < maxLen; i++)
            {
                if (sourceDir[i] != targetDir[i])
                {
                    break;
                }
            }

            // Return string after position where they differ
            return sourceDir[i..];
        }
    }
}
