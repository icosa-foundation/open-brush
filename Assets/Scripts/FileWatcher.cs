// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.IO;

namespace TiltBrush
{
    public class FileWatcher : IDisposable
    {
        private System.IO.FileSystemWatcher m_InternalFileWatcher;

        // Watch only this folder. On Mono, a recursive scan of one large library can
        // delay unrelated notifications because all watchers share a polling thread.
        public FileWatcher(string path, string filter = "*.*")
        {
            if (App.PlatformConfig.UseFileSystemWatcher)
            {
                m_InternalFileWatcher = new FileSystemWatcher(path, filter);
                AddEventsToInternalFileWatcher();
            }
        }

        void AddEventsToInternalFileWatcher()
        {
            m_InternalFileWatcher.Created += (sender, args) =>
            {
                if (FileCreated != null) { FileCreated(this, args); }
            };
            m_InternalFileWatcher.Changed += (sender, args) =>
            {
                if (FileChanged != null) { FileChanged(this, args); }
            };
            m_InternalFileWatcher.Deleted += (sender, args) =>
            {
                if (FileDeleted != null) { FileDeleted(this, args); }
            };
            m_InternalFileWatcher.Renamed += (sender, args) =>
            {
                // Consumers already understand delete/create pairs, and a rename is one.
                // Forward both identities so a renamed file or directory removes its old
                // entry as well as adding the new one.
                FileDeleted?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Deleted,
                    Path.GetDirectoryName(args.OldFullPath), Path.GetFileName(args.OldFullPath)));
                FileCreated?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Created,
                    Path.GetDirectoryName(args.FullPath), Path.GetFileName(args.FullPath)));
            };
        }

        // Wrap any FileSystemWatcher members that need to be accessed.
        public NotifyFilters NotifyFilter
        {
            get
            {
                if (m_InternalFileWatcher != null)
                {
                    return m_InternalFileWatcher.NotifyFilter;
                }
                else
                {
                    // This is the default combo for System.IO.FileSystemWatcher.NotifyFilter.
                    return NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName;
                }
            }
            set
            {
                if (m_InternalFileWatcher != null)
                {
                    m_InternalFileWatcher.NotifyFilter = value;
                }
            }
        }

        public bool EnableRaisingEvents
        {
            get
            {
                if (m_InternalFileWatcher != null)
                {
                    return m_InternalFileWatcher.EnableRaisingEvents;
                }
                else
                {
                    return true;
                }
            }
            set
            {
                if (m_InternalFileWatcher != null)
                {
                    m_InternalFileWatcher.EnableRaisingEvents = value;
                }
            }
        }

        public event FileSystemEventHandler FileChanged;
        public event FileSystemEventHandler FileCreated;
        public event FileSystemEventHandler FileDeleted;

        public void Dispose()
        {
            if (m_InternalFileWatcher != null)
            {
                m_InternalFileWatcher.EnableRaisingEvents = false;
                m_InternalFileWatcher.Dispose();
                m_InternalFileWatcher = null;
            }
        }
    }
} // namespace TiltBrush
