using System;
using System.Text.Json.Serialization;

namespace MCEMonitorClient.Shared.Models
{
    public class ServerEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Name { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public int Port { get; set; } = 8083;

        // Identifiants stockés dans SecureStorage (Android), jamais dans le JSON
        [JsonIgnore]
        public string Username { get; set; } = "";

        [JsonIgnore]
        public string Password { get; set; } = "";

        public string ServiceType { get; set; } = "";
        public bool Enabled { get; set; } = true;

        [JsonIgnore]
        public string FullUrl =>
            string.IsNullOrWhiteSpace(BaseUrl)
                ? ""
                : $"{BaseUrl.TrimEnd('/')}:{Port}";

        /// <summary>
        /// Adresse à ouvrir dans un navigateur. Le port est omis quand c'est celui du
        /// schéma — 443 en HTTPS, 80 en HTTP : « https://hote:443 » s'affiche
        /// « https://hote » une fois dans le navigateur, autant le dire tout de suite.
        /// </summary>
        [JsonIgnore]
        public string WebUrl
        {
            get
            {
                if (string.IsNullOrWhiteSpace(FullUrl)) return "";

                if (!Uri.TryCreate(FullUrl, UriKind.Absolute, out var uri))
                    return FullUrl;

                bool portParDefaut = (uri.Scheme == "https" && uri.Port == 443)
                                  || (uri.Scheme == "http"  && uri.Port == 80);

                return portParDefaut ? $"{uri.Scheme}://{uri.Host}" : uri.ToString();
            }
        }

        [JsonIgnore]
        public string ApiSummaryUrl =>
            string.IsNullOrWhiteSpace(FullUrl) ? "" : $"{FullUrl}/api/summary";
    }
}