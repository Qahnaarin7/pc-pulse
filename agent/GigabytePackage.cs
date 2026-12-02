using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

static class GigabytePackage
{
    private const string Family = "CLEVOCO.FnhotkeysandOSD_6h6z29zh29qx0";
    private const int InsufficientBuffer = 122;

    internal static string? FindLibrary() => FindFile("InsydeDCHU.dll");

    // Finds a vendor DLL in the Control Center package (CC40 first, then FnKey) and returns a verified local copy.
    internal static string? FindFile(string name)
    {
        uint count = 0, characters = 0;
        if (GetPackagesByPackageFamily(Family, ref count, 0, ref characters, 0) != InsufficientBuffer ||
            count is 0 or > 32 || characters is 0 or > 16384)
            return null;
        var names = Marshal.AllocHGlobal(checked((int)count * nint.Size));
        var buffer = Marshal.AllocHGlobal(checked((int)characters * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, names, ref characters, buffer) != 0)
                return null;
            for (var index = 0; index < count; index++)
            {
                var fullName = Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, index * nint.Size));
                if (fullName is null)
                    continue;
                uint length = 0;
                if (GetPackagePathByFullName(fullName, ref length, null) != InsufficientBuffer || length is 0 or > 32768)
                    continue;
                var path = new StringBuilder((int)length);
                if (GetPackagePathByFullName(fullName, ref length, path) != 0)
                    continue;
                foreach (var library in new[] { Path.Combine(path.ToString(), "FnKey", "CC40", name), Path.Combine(path.ToString(), "FnKey", name) })
                {
                    if (File.Exists(library))
                        return CacheLibrary(library, name);
                }
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.FreeHGlobal(names);
        }
    }

    private static string CacheLibrary(string library, string name)
    {
        var bytes = File.ReadAllBytes(library);
        var hash = SHA256.HashData(bytes);
        var folder = Path.Combine(PairingIdentity.StateDirectory, "oem", Convert.ToHexString(hash));
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, name);
        if (File.Exists(target) && SHA256.HashData(File.ReadAllBytes(target)).AsSpan().SequenceEqual(hash))
            return target;
        var pending = Path.Combine(folder, Guid.NewGuid() + ".tmp");
        try
        {
            File.WriteAllBytes(pending, bytes);
            File.Move(pending, target, true);
            return target;
        }
        finally { File.Delete(pending); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, nint names, ref uint characters, nint buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder? path);
}
