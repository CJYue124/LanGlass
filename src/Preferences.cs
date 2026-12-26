using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LanGlass
{
    // Per-user UI preferences only. Never store pairing codes, peers or file names.
    internal sealed class Preferences
    {
        public string Name = "Windows 电脑", Adapter = "", Folder = "", Quality = "clear";
        public int Fps = 30, Minutes = 5, Width = 944, Height = 608;
        public bool Discovery = true, AllowControl = true, Maximized;

        private static string FileName
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LanGlass", "preferences.txt");
            }
        }

        public static bool ValidName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 24 || name != name.Trim()) return false;
            foreach (char c in name)
            {
                var category = Char.GetUnicodeCategory(c);
                if (category == UnicodeCategory.Control || category == UnicodeCategory.Format ||
                    category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator ||
                    category == UnicodeCategory.Surrogate) return false;
            }
            return true;
        }

        public static Preferences Load()
        {
            try
            {
                var file = new FileInfo(FileName);
                if (file.Exists && file.Length <= 16384) return Parse(File.ReadAllLines(file.FullName));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return new Preferences();
        }

        internal static Preferences Parse(IEnumerable<string> lines)
        {
            var p = new Preferences();
            foreach (string line in lines)
            {
                var pair = line.Split(new[] {'='}, 2);
                if (pair.Length != 2) continue;
                string v = pair[1];
                int n;
                Int32.TryParse(v, out n);
                switch (pair[0])
                {
                    case "name": if (ValidName(v)) p.Name = v; break;
                    case "adapter": if (v.Length <= 128) p.Adapter = v; break;
                    case "folder":
                        if (v.Length <= 260 && v.Length >= 3 && Char.IsLetter(v[0]) && v[1] == ':' &&
                            v[2] == '\\' && v.IndexOfAny(Path.GetInvalidPathChars()) < 0) p.Folder = v;
                        break;
                    case "quality": if (v == "smooth" || v == "native" || v == "clear") p.Quality = v; break;
                    case "fps": if (n == 30 || n == 24 || n == 15) p.Fps = n; break;
                    case "minutes": if (n == 2 || n == 5 || n == 10) p.Minutes = n; break;
                    case "discovery": p.Discovery = v == "1"; break;
                    case "control": p.AllowControl = v == "1"; break;
                    case "maximized": p.Maximized = v == "1"; break;
                    case "width": if (n >= 712 && n <= 7680) p.Width = n; break;
                    case "height": if (n >= 478 && n <= 4320) p.Height = n; break;
                }
            }
            return p;
        }

        internal string[] Lines()
        {
            return new[] { "name=" + Name, "adapter=" + Adapter, "folder=" + Folder, "quality=" + Quality,
                "fps=" + Fps, "minutes=" + Minutes, "discovery=" + (Discovery ? "1" : "0"),
                "control=" + (AllowControl ? "1" : "0"), "maximized=" + (Maximized ? "1" : "0"),
                "width=" + Width, "height=" + Height };
        }

        public bool Save()
        {
            string path = FileName;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(temp, Lines(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }
    }
}
