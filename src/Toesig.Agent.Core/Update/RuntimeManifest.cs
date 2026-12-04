using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace Toesig.Agent.Core.Update;

/// <summary>
/// The runtime a build carries (ADR-0085 decision 4 as amended on 2026-12-04): every file of a package that is not Toesig's own, named with
/// its SHA-256, one list for each processor. SignPath signs only a project's own files, so the runtime's files carry Microsoft's signature,
/// not the one the updater asks of Toesig's; instead each is held to this list, which is compiled into Toesig.Agent.Core.dll and so covered
/// by that library's signature. The list is generated from the runtime the release is built with (<c>scripts/package.ps1 -WriteRuntimeList</c>)
/// and committed, so a runtime change is a reviewed change, and the package build refuses a package that differs from it.
/// </summary>
public sealed class RuntimeManifest
{
    /// <summary>The prefix of each list's resource name; the processor's runtime identifier and <c>.txt</c> follow.</summary>
    public const string ResourcePrefix = "Toesig.Agent.Core.Update.runtime-";

    private const int MostFiles = 1000;
    private const int LargestList = 256 * 1024;

    private RuntimeManifest(Dictionary<string, string> files) => Files = files;

    /// <summary>Each file's name, exactly as it is in the package, and its SHA-256 in lower-case hexadecimal.</summary>
    public IReadOnlyDictionary<string, string> Files { get; }

    /// <summary>The runtime identifier of the processor this agent was built for (an x64 agent running on Arm hardware is x64): an update is for it.</summary>
    public static string ThisProcessor => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    /// <summary>The list compiled into this build for <paramref name="processor"/>, or null if it holds none.</summary>
    public static RuntimeManifest? Compiled(string processor)
    {
        using Stream? stream = typeof(RuntimeManifest).Assembly.GetManifestResourceStream(ResourcePrefix + processor + ".txt");
        if (stream is null || stream.Length > LargestList)
        {
            return null;
        }

        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// The list another build's Toesig.Agent.Core.dll carries for <paramref name="processor"/>, read from the file at <paramref name="library"/>
    /// without loading it: nothing in the new build runs before it has been checked. Null when the file is not a library, holds no such list,
    /// or the list does not read as one.
    /// </summary>
    public static RuntimeManifest? ReadFrom(string library, string processor)
    {
        ArgumentNullException.ThrowIfNull(library);
        string wanted = ResourcePrefix + processor + ".txt";
        try
        {
            using FileStream file = File.OpenRead(library);
            using var pe = new PEReader(file);
            if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } cor)
            {
                return null;
            }

            MetadataReader metadata = pe.GetMetadataReader();
            foreach (ManifestResourceHandle handle in metadata.ManifestResources)
            {
                ManifestResource resource = metadata.GetManifestResource(handle);
                if (!resource.Implementation.IsNil || !metadata.StringComparer.Equals(resource.Name, wanted))
                {
                    continue;
                }

                // An embedded resource is a length and its bytes, at its offset in the library's resources, all within the resources'
                // own size as the library states it.
                DirectoryEntry resources = cor.ResourcesDirectory;
                if (resources.RelativeVirtualAddress <= 0 || resources.Size <= 4 || resource.Offset < 0 || resource.Offset > resources.Size - 4)
                {
                    return null;
                }

                PEMemoryBlock block = pe.GetSectionData(resources.RelativeVirtualAddress);
                int available = Math.Min(block.Length, resources.Size);
                if (resource.Offset > available - 4)
                {
                    return null;
                }

                BlobReader reader = block.GetReader((int)resource.Offset, available - (int)resource.Offset);
                int length = reader.ReadInt32();
                if (length < 0 || length > LargestList || length > reader.RemainingBytes)
                {
                    return null;
                }

                return Parse(new UTF8Encoding(false, true).GetString(reader.ReadBytes(length)));
            }

            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or DecoderFallbackException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// A list as written: one file a line, its SHA-256 in lower-case hexadecimal, two spaces and its plain name, in the order of the names.
    /// Null for anything else (a malformed line, a name said twice, a name with a folder in it, an empty list), never a partial list.
    /// </summary>
    public static RuntimeManifest? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // Names are matched exactly; two that differ only in case, which Windows would take for one file, refuse the list.
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Length < 67 || line[64] != ' ' || line[65] != ' ')
            {
                return null;
            }

            string hash = line[..64], name = line[66..];
            if (!hash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')) || !PlainName(name)
                || (previous is not null && string.CompareOrdinal(previous, name) >= 0) || !seen.Add(name) || !files.TryAdd(name, hash) || files.Count > MostFiles)
            {
                return null;
            }

            previous = name;
        }

        return files.Count == 0 ? null : new RuntimeManifest(files);
    }

    /// <summary>The list as <see cref="Parse"/> reads it, for <c>scripts/package.ps1</c>'s counterpart and the tests.</summary>
    public static string Write(IEnumerable<KeyValuePair<string, string>> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var text = new StringBuilder();
        foreach ((string name, string hash) in files.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            text.Append(hash).Append("  ").Append(name).Append('\n');
        }

        return text.ToString();
    }

    // A name and nothing more: no folder, no stream, no part ending in a dot or a space, nothing Windows reads as more than a file's name.
    private static bool PlainName(string name) =>
        name.Length is > 0 and <= 128 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !name.EndsWith('.') && !name.StartsWith('.');
}
