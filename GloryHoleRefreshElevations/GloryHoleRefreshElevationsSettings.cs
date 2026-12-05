using System;
using System.IO;
using System.Reflection;
using System.Xml;
using System.Xml.Serialization;

namespace GloryHoleRefreshElevations
{
    public class GloryHoleRefreshElevationsSettings
    {
        public string RefreshElevationsOptionButtonName { get; set; } = "rbt_AllProject";
        public string RoundHolesPositionButtonName { get; set; } = "radioButton_RoundHolesPositionYes";
        public string RoundHolePositionIncrementValue { get; set; } = "5";

        public string RoundHolesLocationButtonName { get; set; } = "radioButton_RoundHolesLocationNo";
        public string RoundHoleLocationIncrementValue { get; set; } = "5";

        public bool UpdaterOn { get; set; } = true;

        private static string? GetDefaultSettingsFilePath()
        {
            string? assemblyPath = Assembly.GetExecutingAssembly().Location;
            string? directory = string.IsNullOrWhiteSpace(assemblyPath)
                ? null
                : Path.GetDirectoryName(assemblyPath);
            return string.IsNullOrWhiteSpace(directory)
                ? null
                : Path.Combine(directory, "GloryHoleRefreshElevationsSettings.xml");
        }

        public static GloryHoleRefreshElevationsSettings? GetSettings(string? overrideFilePath = null)
        {
            string? filePath = string.IsNullOrWhiteSpace(overrideFilePath)
                ? GetDefaultSettingsFilePath()
                : overrideFilePath;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var readerSettings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using XmlReader reader = XmlReader.Create(fs, readerSettings);
                var serializer = new XmlSerializer(typeof(GloryHoleRefreshElevationsSettings));
                return serializer.Deserialize(reader) as GloryHoleRefreshElevationsSettings;
            }
            catch
            {
                return null;
            }
        }

        public void SaveSettings(string? overrideFilePath = null)
        {
            string? filePath = string.IsNullOrWhiteSpace(overrideFilePath)
                ? GetDefaultSettingsFilePath()
                : overrideFilePath;
            if (string.IsNullOrWhiteSpace(filePath))
                throw new InvalidOperationException("Не определён путь к файлу настроек.");

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string tempPath = Path.Combine(
                directory ?? string.Empty,
                Path.GetFileName(filePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var serializer = new XmlSerializer(typeof(GloryHoleRefreshElevationsSettings));
                    serializer.Serialize(fs, this);
                    fs.Flush(true);
                }

                if (File.Exists(filePath))
                {
                    File.Replace(tempPath, filePath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, filePath);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }
    }
}
