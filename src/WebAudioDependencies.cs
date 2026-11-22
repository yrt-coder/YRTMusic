// YRT-GPT. Resolve only the app-shipped SDK and loader, never an installed browser.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;

namespace YrtMusic
{
    internal static class WebAudioDependencies
    {
        private static readonly object gate = new object();
        private static bool initialized;
        private static Assembly core;
        private static IntPtr nativeLoader;
        private static readonly List<FileStream> verifiedFiles = new List<FileStream>();
        private const string CoreSha256 = "ACDD517B951829F763D1255F32DF1E6A936CB8623A7EBFF6B8B24172DEDE6BD6";
        private const string LoaderSha256 = ArchitectureConfig.WebViewLoaderSha256;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        internal static void Initialize()
        {
            lock (gate)
            {
                if (initialized) return;
                string folder = Path.Combine(Path.GetDirectoryName(typeof(WebAudioDependencies).Assembly.Location), "Components", "Browser");
                string sdk = Path.Combine(folder, "Microsoft.Web.WebView2.Core.dll"), loader = Path.Combine(folder, "WebView2Loader.dll");
                if (!File.Exists(sdk) || !File.Exists(loader)) throw new FileNotFoundException(I18n.T("The bundled browser component is missing or incomplete. Reinstall the full YRT Music package."));
                for (string current = folder; !String.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException(I18n.T("The bundled browser component cannot be a linked folder. Reinstall the full YRT Music package."));
                foreach (string path in new[] { sdk, loader }) if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException(I18n.T("The bundled browser component cannot be a linked file. Reinstall the full YRT Music package."));
                VerifyPinnedFiles(folder);
                nativeLoader = LoadLibraryEx(loader, IntPtr.Zero, 0x100 | 0x800);
                if (nativeLoader == IntPtr.Zero) throw new IOException(I18n.T("The audio component could not be loaded. Reinstall the complete application."));
                core = Assembly.LoadFrom(sdk);
                AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs args)
                {
                    AssemblyName requested = new AssemblyName(args.Name), actual = core.GetName();
                    return requested.Name == actual.Name && requested.Version == actual.Version &&
                        String.Equals(requested.CultureName ?? "", actual.CultureName ?? "", StringComparison.OrdinalIgnoreCase) &&
                        (requested.GetPublicKeyToken() ?? new byte[0]).SequenceEqual(actual.GetPublicKeyToken() ?? new byte[0]) ? core : null;
                };
                MethodInfo setFolder = core.GetType("Microsoft.Web.WebView2.Core.CoreWebView2Environment").GetMethod("SetLoaderDllFolderPath", BindingFlags.Static | BindingFlags.Public);
                if (setFolder != null) setFolder.Invoke(null, new object[] { folder });
                initialized = true;
            }
        }
        private static void VerifyPinnedFiles(string folder)
        {
            if (verifiedFiles.Count != 0) return;
            List<FileStream> acquired = new List<FileStream>();
            try
            {
                // These constants come from the reviewed source-time vendor lock.
                // The ordinary runtime bundle needs only the original DLL bytes.
                VerifyOne(folder, "Microsoft.Web.WebView2.Core.dll", 703328, CoreSha256, acquired);
                VerifyOne(folder, "WebView2Loader.dll", ArchitectureConfig.WebViewLoaderLength, LoaderSha256, acquired);
                verifiedFiles.AddRange(acquired); acquired.Clear();
            }
            catch { throw new IOException(I18n.T("The bundled browser component failed its integrity check. Reinstall the full YRT Music package.")); }
            finally { foreach (FileStream stream in acquired) stream.Dispose(); }
        }
        private static void VerifyOne(string folder, string name, long length, string digest, List<FileStream> acquired)
        {
            string path = Path.Combine(folder, name);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); acquired.Add(stream);
            if (stream.Length != length || Hash(stream) != digest) throw new InvalidDataException();
            stream.Position = 0;
        }
        private static string Hash(Stream stream)
        { using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""); }
    }
}
