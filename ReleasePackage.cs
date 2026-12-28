using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// A release signature covers the project, exact version and SHA-256 of the entire ZIP.
// Only files listed in the running, trusted build may be replaced by an update.
internal sealed class ReleasePackage
{
    internal const string Launcher = "ZapretPortable.exe";
    internal const int Limit = 32 * 1024 * 1024;
    internal const string Project = "xb0dyax/Zapret-Portable";
    internal readonly string Version;
    private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

    internal static bool IsVersion(string value)
    {
        return value != null && Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]{0,5})(?:\.(?:0|[1-9][0-9]{0,5})){2}\z");
    }

    internal static string Resource(string name)
    {
        using (var stream = typeof(ReleasePackage).Assembly.GetManifestResourceStream(name))
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd().Trim();
        }
    }

    internal static byte[] ReadBounded(Stream stream, int limit)
    {
        using (var buffer = new MemoryStream())
        {
            byte[] chunk = new byte[32768];
            int count;
            while ((count = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + count > limit) throw new InvalidDataException("Слишком большой файл.");
                buffer.Write(chunk, 0, count);
            }
            return buffer.ToArray();
        }
    }

    internal static byte[] SignedMessage(string version, byte[] zip)
    {
        using (var sha = SHA256.Create())
            return Encoding.ASCII.GetBytes(Project + "\nv" + version + "\n" +
                BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", "") + "\n");
    }

    internal ReleasePackage(string version, byte[] zip, byte[] signature, string publicKey, string inventory)
    {
        if (!IsVersion(version) || zip.Length > Limit || string.IsNullOrEmpty(publicKey) || string.IsNullOrEmpty(inventory))
            throw new InvalidDataException("Неверные данные выпуска.");
        Version = version;
        using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
        {
            rsa.PersistKeyInCsp = false;
            rsa.FromXmlString(publicKey);
            if (!rsa.PublicOnly || rsa.KeySize < 3072 ||
                !rsa.VerifyData(SignedMessage(version, zip), CryptoConfig.MapNameToOID("SHA256"), signature))
                throw new CryptographicException("Подпись не подтверждена.");
        }
        var allowed = new HashSet<string>(inventory.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        int remaining = Limit * 2;
        using (var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName;
                if (!allowed.Remove(name) || entry.Length > remaining || name.Contains("\\") || name.Contains(":") ||
                    name.Split('/').Any(s => s.Length == 0 || s.EndsWith(".") || s.EndsWith(" ")) ||
                    !(name == Launcher || name.StartsWith("flowseal/", StringComparison.Ordinal) ||
                        name.StartsWith("licenses/", StringComparison.Ordinal)) ||
                    name.EndsWith("-user.txt", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Лишний файл в выпуске.");
                using (var stream = entry.Open())
                {
                    byte[] data = ReadBounded(stream, remaining);
                    if (data.Length != entry.Length || (name == Launcher && data.Length == 0)) throw new InvalidDataException();
                    files.Add(name, data);
                    remaining -= data.Length;
                }
            }
        }
        if (allowed.Count != 0 || !files.ContainsKey(Launcher)) throw new InvalidDataException("В выпуске не хватает файлов.");
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Папка или файл перенаправлены.");
    }

    // Create only subdirectories from the embedded inventory. Never unpack arbitrary paths.
    private static string Target(string root, string name)
    {
        RejectLink(root);
        var parts = name.Split('/');
        foreach (string part in parts.Take(parts.Length - 1))
        {
            root = Path.Combine(root, part);
            Directory.CreateDirectory(root);
            RejectLink(root);
        }
        var file = Path.Combine(root, parts.Last());
        if (File.Exists(file)) RejectLink(file);
        return file;
    }

    internal void Install(string root, bool fresh, Action<string> validate, Action committed)
    {
        string work = Path.Combine(root, ".zapret-" + Guid.NewGuid().ToString("N"));
        var changes = new Stack<Action>();
        var replacements = new List<KeyValuePair<string, string>>();
        var temporary = new List<string>();
        var old = new List<string>();
        bool success = false;
        RejectLink(root);
        Directory.CreateDirectory(work);
        try
        {
            foreach (var pair in files.OrderBy(f => f.Key == Launcher))
            {
                var target = Target(root, pair.Key);
                var staged = Path.Combine(work, Guid.NewGuid().ToString("N"));
                using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temporary.Add(staged);
                    stream.Write(pair.Value, 0, pair.Value.Length);
                    stream.Flush(true);
                }
                if (pair.Key == Launcher) validate(staged);
                if (File.Exists(target))
                {
                    if (fresh) throw new IOException("Для установки выберите пустую папку.");
                    if (new FileInfo(target).Length == pair.Value.Length && File.ReadAllBytes(target).SequenceEqual(pair.Value))
                        continue;
                }
                replacements.Add(new KeyValuePair<string, string>(pair.Key, staged));
            }
            // Validate and flush the entire package before moving the first live file.
            foreach (var item in replacements)
            {
                string target = Target(root, item.Key), staged = item.Value;
                if (!File.ReadAllBytes(staged).SequenceEqual(files[item.Key]))
                    throw new InvalidDataException("Содержимое обновления изменилось.");
                if (File.Exists(target))
                {
                    if (fresh) throw new IOException("Для установки выберите пустую папку.");
                    var backup = staged + ".old";
                    File.Move(target, backup);
                    old.Add(backup);
                    changes.Push(delegate { File.Move(backup, target); });
                }
                File.Move(staged, target);
                changes.Push(delegate { File.Move(target, staged); });
            }
            committed();
            success = true;
        }
        catch
        {
            bool restored = true;
            while (changes.Count > 0)
            {
                try { changes.Pop()(); }
                catch (Exception) { restored = false; }
            }
            if (!restored) throw new IOException("Не удалось вернуть все файлы. Сохраните резервную папку " + work);
            throw;
        }
        finally
        {
            foreach (var file in temporary.Concat(success ? (IEnumerable<string>)old : new string[0]))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { Directory.Delete(work); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
