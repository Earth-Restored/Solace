using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using BitcoderCZ.IO;

namespace Solace.Common.Utils;

#pragma warning disable CA1708 // Identifiers should differ by more than case
public static class IOExtenions
#pragma warning restore CA1708 // Identifiers should differ by more than case
{
    extension(ZipArchiveEntry entry)
    {
        public bool IsDirectory => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\') || entry.Name.Length is 0;
    }

    extension(File)
    {
        public static FileStream OpenWriteNew(string path)
            => File.Open(path, FileMode.Create, FileAccess.Write, FileShare.Read);

        /// <summary>
        /// Finds the newest file matching the template that satisfies the version constraints:
        /// Must have the exact same Major version, and a Minor/Patch version greater than or equal to the minVersion.
        /// </summary>
        /// <param name="directory">The directory to search inside.</param>
        /// <param name="minVersion">The minimum allowed version.</param>
        /// <param name="template">The filename template containing "{{version}}".</param>
        /// <param name="path">The full path to the newest compatible file, or null if none are found.</param>
        public static bool TryFindCompatibleFile(string directory, Version minVersion, string template, [MaybeNullWhen(false)] out string path)
        {
            if (!Directory.Exists(directory))
            {
                path = null;
                return false;
            }

            const string VersionPlaceholder = "___VERSION_PLACEHOLDER___";
            var templateWithToken = template.Replace("{{version}}", VersionPlaceholder, StringComparison.Ordinal);
            var escapedTemplate = Regex.Escape(templateWithToken);

            var pattern = "^" + escapedTemplate.Replace(VersionPlaceholder, @"(?<version>\d+(?:\.\d+)+)", StringComparison.Ordinal) + "$";

            var regex = new Regex(pattern, RegexOptions.CultureInvariant, matchTimeout: TimeSpan.FromMilliseconds(200));

            var bestMatch = Directory.EnumerateFiles(directory)
                .Select(Path.GetFileName)
                .WhereNotNull()
                .Select(name => new { Name = name, Match = regex.Match(name) })
                .Where(x => x.Match.Success)
                .Select(x =>
                {
                    if (Version.TryParse(x.Match.Groups["version"].Value, out var parsedVersion))
                    {
                        if (minVersion.Revision != -1 && parsedVersion.Revision == -1)
                        {
                            parsedVersion = new Version(parsedVersion.Major, parsedVersion.Minor, parsedVersion.Build, 0);
                        }

                        return (x.Name, Version: parsedVersion);
                    }

                    return ((string Name, Version Version)?)null;
                })
                .Where(x => x is { } tupple &&
                    tupple.Version.Major == minVersion.Major &&
                    tupple.Version >= minVersion)
                .OrderByDescending(x => x!.Value.Version)
                .FirstOrDefault();

            if (bestMatch is null)
            {
                path = null;
                return false;
            }

            path = Path.Combine(directory, bestMatch.Value.Name);
            return true;
        }
    }

    extension(AbsoluteFile file)
    {
        public long SafeLength
        {
            get
            {
                if (!file.Exists)
                {
                    return 0;
                }

                return file.Length;
            }
        }

        public void SafeDelete()
        {
            try
            {
                file.Delete();
            }
            catch (DirectoryNotFoundException)
            {
            }
        }

        public bool CanExecute()
        {
            if (!file.Exists)
            {
                return false;
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    return IsWindowsExecutable(file);
                }

                return file.IsUnixExecutable();
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private bool IsWindowsExecutable()
        {
            if (string.IsNullOrEmpty(file.Extension))
            {
                return false;
            }

            var pathExt = Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD";
            var extensions = pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries);

            return extensions.Any(extension => file.ExtensionSpan.Equals(extension.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase));
        }

        [UnsupportedOSPlatform("windows")]
        private bool IsUnixExecutable()
        {
            const UnixFileMode ExecuteFlags = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

            return (file.UnixFileMode & ExecuteFlags) != UnixFileMode.None;
        }
    }

    extension(IDirectory directory)
    {
        public long Length => directory.EnumerateFiles(SearchOption.AllDirectories).Sum(file => file.Length);

        public long SafeLength
        {
            get
            {
                if (!directory.Exists)
                {
                    return 0;
                }

                return directory.Length;
            }
        }

        public bool TryCreate()
        {
            try
            {
                directory.Create();
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        public void SafeDelete(bool recursive)
        {
            try
            {
                directory.Delete(recursive);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }
}