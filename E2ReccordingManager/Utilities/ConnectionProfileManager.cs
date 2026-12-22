using E2ReccordingManager.Models;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace E2ReccordingManager.Utilities
{
    public class ConnectionProfileManager
    {
        private readonly string settingsPath;
        private readonly string lastProfilePath;
        private List<ConnectionProfile> profiles = new();

        public ConnectionProfileManager()
        {
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "E2RecordingManager");
            
            Directory.CreateDirectory(appDataPath);
            settingsPath = Path.Combine(appDataPath, "connections.json");
            lastProfilePath = Path.Combine(appDataPath, "lastprofile.txt");
            LoadProfiles();
        }

        /// <summary>
        /// How a profile is stored. Passwords are encrypted for the current Windows user;
        /// Password is only read, to upgrade files written by earlier versions.
        /// </summary>
        private class StoredProfile
        {
            public string Name { get; set; } = "Default";
            public string Host { get; set; } = string.Empty;
            public int Port { get; set; } = 80;
            public string Username { get; set; } = "root";
            public string? ProtectedPassword { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Password { get; set; }
        }

        private void LoadProfiles()
        {
            try
            {
                if (File.Exists(settingsPath))
                {
                    var stored = JsonSerializer.Deserialize<List<StoredProfile>>(File.ReadAllText(settingsPath)) ?? new();
                    profiles = stored.Select(s => new ConnectionProfile
                    {
                        Name = s.Name,
                        Host = s.Host,
                        Port = s.Port,
                        Username = s.Username,
                        Password = s.Password ?? Unprotect(s.ProtectedPassword)
                    }).ToList();

                    if (stored.Any(s => s.Password != null))
                    {
                        SaveProfiles();
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading profiles: {ex.Message}");
                KeepUnreadableFile();
            }

            profiles = new List<ConnectionProfile> { new ConnectionProfile { Name = "Default" } };
        }

        /// <summary>
        /// Keeps a copy of a file that could not be read, because the next save replaces it.
        /// </summary>
        private void KeepUnreadableFile()
        {
            try
            {
                File.Copy(settingsPath, settingsPath + ".bak", overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error backing up profiles: {ex.Message}");
            }
        }

        private static string Protect(string password)
        {
            return Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));
        }

        private static string Unprotect(string? protectedPassword)
        {
            if (string.IsNullOrEmpty(protectedPassword)) return string.Empty;

            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                // Saved by another Windows user or on another computer: the password must be entered again
                return string.Empty;
            }
        }

        private void SaveProfiles()
        {
            try
            {
                var stored = profiles.Select(p => new StoredProfile
                {
                    Name = p.Name,
                    Host = p.Host,
                    Port = p.Port,
                    Username = p.Username,
                    ProtectedPassword = p.Password.Length == 0 ? null : Protect(p.Password)
                });
                File.WriteAllText(settingsPath, JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error saving profiles: {ex.Message}");
            }
        }

        public List<ConnectionProfile> GetAllProfiles()
        {
            return profiles.Select(p => p.Clone()).ToList();
        }

        public ConnectionProfile? GetProfile(string name)
        {
            // Return a copy so edits only take effect through SaveProfile
            return profiles.FirstOrDefault(p => p.Name == name)?.Clone();
        }

        public void SaveProfile(ConnectionProfile profile)
        {
            var existing = profiles.FirstOrDefault(p => p.Name == profile.Name);
            if (existing != null)
            {
                existing.Host = profile.Host;
                existing.Port = profile.Port;
                existing.Username = profile.Username;
                existing.Password = profile.Password;
            }
            else
            {
                profiles.Add(profile.Clone());
            }
            SaveProfiles();
        }

        public void DeleteProfile(string name)
        {
            profiles.RemoveAll(p => p.Name == name);
            SaveProfiles();
        }

        public string? GetLastUsedProfile()
        {
            try
            {
                if (File.Exists(lastProfilePath))
                {
                    return File.ReadAllText(lastProfilePath).Trim();
                }
            }
            catch
            {
                // Ignore errors
            }
            return null;
        }

        public void SaveLastUsedProfile(string profileName)
        {
            try
            {
                File.WriteAllText(lastProfilePath, profileName);
            }
            catch
            {
                // Ignore errors
            }
        }
    }
}
