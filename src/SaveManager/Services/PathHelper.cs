using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SaveManager.Services
{
    public static class PathHelper
    {
        public const string GameDirVariable = "{GameDir}";
        public const string EmulatorDirVariable = "{EmulatorDir}";
        public const string PlayniteDirVariable = "{PlayniteDir}";
        public const string PlayniteDataVariable = "{PlayniteData}";

        /// <summary>Pasta de instalação do Playnite (definida pelo plugin ao iniciar).</summary>
        public static string PlayniteDir { get; set; }

        /// <summary>Pasta de dados do Playnite (biblioteca e configurações).</summary>
        public static string PlayniteDataDir { get; set; }

        /// <summary>
        /// Variáveis conhecidas, da mais específica para a menos específica.
        /// Além destas, qualquer variável de ambiente do Windows (%NOME%) é aceita ao resolver.
        /// </summary>
        public static List<KeyValuePair<string, string>> KnownVariables()
        {
            var user = Folder(Environment.SpecialFolder.UserProfile);
            var list = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(PlayniteDataVariable, PlayniteDataDir),
                new KeyValuePair<string, string>(PlayniteDirVariable, PlayniteDir),
                new KeyValuePair<string, string>("%LOCALLOW%", string.IsNullOrEmpty(user) ? null : Path.Combine(user, "AppData", "LocalLow")),
                new KeyValuePair<string, string>("%SAVEDGAMES%", string.IsNullOrEmpty(user) ? null : Path.Combine(user, "Saved Games")),
                new KeyValuePair<string, string>("%LOCALAPPDATA%", Folder(Environment.SpecialFolder.LocalApplicationData)),
                new KeyValuePair<string, string>("%APPDATA%", Folder(Environment.SpecialFolder.ApplicationData)),
                new KeyValuePair<string, string>("%PROGRAMDATA%", Folder(Environment.SpecialFolder.CommonApplicationData)),
                new KeyValuePair<string, string>("%DOCUMENTS%", Folder(Environment.SpecialFolder.MyDocuments)),
                new KeyValuePair<string, string>("%DESKTOP%", Folder(Environment.SpecialFolder.DesktopDirectory)),
                new KeyValuePair<string, string>("%PROGRAMFILES(X86)%", Folder(Environment.SpecialFolder.ProgramFilesX86)),
                new KeyValuePair<string, string>("%PROGRAMFILES%", Folder(Environment.SpecialFolder.ProgramFiles)),
                new KeyValuePair<string, string>("%PUBLIC%", Environment.GetEnvironmentVariable("PUBLIC")),
                new KeyValuePair<string, string>("%USERPROFILE%", user)
            };
            return list.Where(p => !string.IsNullOrWhiteSpace(p.Value))
                       .OrderByDescending(p => p.Value.Length).ToList();
        }

        private static string Folder(Environment.SpecialFolder f)
        {
            try { return Environment.GetFolderPath(f); } catch { return null; }
        }

        /// <summary>Troca os tokens do Playnite e os extras do Windows pelos caminhos reais.</summary>
        private static string ExpandKnownVariables(string path)
        {
            foreach (var variable in KnownVariables())
            {
                if (path.IndexOf(variable.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    path = Regex.Replace(path, Regex.Escape(variable.Key), variable.Value.Replace("$", "$$"), RegexOptions.IgnoreCase);
                }
            }
            return path;
        }

        /// <summary>
        /// 检查两个路径是否在同一个盘符
        /// </summary>
        public static bool IsSameDrive(string path1, string path2)
        {
            if (string.IsNullOrEmpty(path1) || string.IsNullOrEmpty(path2)) return false;
            try
            {
                var root1 = Path.GetPathRoot(Path.GetFullPath(path1));
                var root2 = Path.GetPathRoot(Path.GetFullPath(path2));
                return string.Equals(root1, root2, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string ConvertToStoragePath(string fullPath, string gameDir, bool useGameRelative)
        {
            return ConvertToStoragePath(fullPath, gameDir, null, useGameRelative);
        }

        /// <summary>
        /// 将绝对路径转换为包含变量的存储路径
        /// </summary>
        public static string ConvertToStoragePath(string fullPath, string gameDir, string emulatorDir, bool useGameRelative)
        {
            try
            {
                var absPath = Path.GetFullPath(fullPath);

                // 1. 尝试转换为游戏相对路径
                if (useGameRelative && !string.IsNullOrEmpty(gameDir))
                {
                    // 确保是绝对路径以便处理
                    var absGameDir = Path.GetFullPath(gameDir);

                    if (IsSameDrive(absPath, absGameDir))
                    {
                        var pathUri = new Uri(absPath);
                        // 确保目录以斜杠结尾以便正确计算相对路径
                        if (!absGameDir.EndsWith(Path.DirectorySeparatorChar.ToString()))
                        {
                            absGameDir += Path.DirectorySeparatorChar;
                        }
                        var gameUri = new Uri(absGameDir);

                        // 确保路径在游戏目录下或者是子目录
                        // 注意：MakeRelativeUri 如果不在同一目录下行为可能不符合预期，
                        // 但如果是同一个盘符，通常能生成相对路径（例如 ..\..\）
                        // 这里我们倾向于只有当路径在游戏目录内部时才转换，或者是兄弟目录？
                        // 原有逻辑 seems to accept any relative path on same drive?
                        // "IsSameDrive" check above suggests it.

                        var relativeUri = gameUri.MakeRelativeUri(pathUri);
                        var relativePath = Uri.UnescapeDataString(relativeUri.ToString()).Replace('/', Path.DirectorySeparatorChar);
                        
                        // 只有当路径看起来像是在游戏目录内或者附近比较合理时？
                        // 如果生成了太多的 ..\.. 可能不太好看，但技术上是可行的。
                        // 这里保留原有逻辑
                        return Path.Combine(GameDirVariable, relativePath);
                    }
                }

                // 2. 尝试转换为模拟器相对路径
                if (!string.IsNullOrEmpty(emulatorDir))
                {
                    var absEmuDir = Path.GetFullPath(emulatorDir);
                    if (IsSameDrive(absPath, absEmuDir))
                    {
                        // 只有当文件在模拟器目录内部时才转换
                        if (absPath.StartsWith(absEmuDir, StringComparison.OrdinalIgnoreCase))
                        {
                            var relative = absPath.Substring(absEmuDir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            return Path.Combine(EmulatorDirVariable, relative);
                        }
                    }
                }

                // 3. Variáveis do Playnite e do Windows (a mais específica vence: ex. %LOCALAPPDATA% antes de %USERPROFILE%)
                foreach (var variable in KnownVariables())
                {
                    var root = variable.Value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (absPath.Equals(root, StringComparison.OrdinalIgnoreCase)) return variable.Key;
                    if (absPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        var relative = absPath.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        return Path.Combine(variable.Key, relative);
                    }
                }

                return fullPath;
            }
            catch
            {
                return fullPath;
            }
        }

        public static string ResolvePath(string storagePath, string gameDir)
        {
            return ResolvePath(storagePath, gameDir, null);
        }

        /// <summary>
        /// 将存储路径解析为绝对路径
        /// </summary>
        public static string ResolvePath(string storagePath, string gameDir, string emulatorDir)
        {
            if (string.IsNullOrEmpty(storagePath)) return storagePath;

            try
            {
                var resolved = storagePath;

                // 1. 替换 {GameDir}
                if (resolved.Contains(GameDirVariable))
                {
                    if (string.IsNullOrEmpty(gameDir)) return resolved; 
                    resolved = resolved.Replace(GameDirVariable, gameDir);
                }

                // 2. 替换 {EmulatorDir}
                if (resolved.Contains(EmulatorDirVariable))
                {
                    if (string.IsNullOrEmpty(emulatorDir)) return resolved;
                    resolved = resolved.Replace(EmulatorDirVariable, emulatorDir);
                }

                // 3. Variáveis do Playnite/Windows e variáveis de ambiente
                resolved = ExpandKnownVariables(resolved);
                resolved = Environment.ExpandEnvironmentVariables(resolved);

                // 4. 规范化路径 (处理 ..\ 等相对符号)
                return Path.GetFullPath(resolved);
            }
            catch
            {
                return storagePath;
            }
        }
    }
}
