using System;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using MediaMonitor.Core.Services;
using MCEMonitor.Languages;
using MediaMonitor.Service.Reports;
using MediaMonitor.Service.Web;
using MediaMonitor.Service.Service;

namespace MediaMonitor.Service.Ipc
{
    /// <summary>
    /// Traite les commandes IPC (lecture, écriture de config, actions).
    /// </summary>
    public class IpcCommandHandler
    {
        private readonly MediaMonitorEngine _engine;

        public IpcCommandHandler(MediaMonitorEngine engine)
        {
            _engine = engine;
        }

        // ---------------------------------------------------------------
        //  Dispatch principal
        // ---------------------------------------------------------------
        public void Handle(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            // Commandes avec argument
            if (command.StartsWith("set-logging ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetLogging(command, writer, server);
                return;
            }

            if (command.StartsWith("set-email-enabled ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetEmailEnabled(command, writer, server);
                return;
            }

            if (command.StartsWith("set-web-enabled ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetWebEnabled(command, writer, server);
                return;
            }

            if (command.StartsWith("set-web-port ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetWebPort(command, writer, server);
                return;
            }

            if (command.StartsWith("set-web-credentials ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetWebCredentials(command, writer, server);
                return;
            }

            if (command.StartsWith("set-retention ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetRetention(command, writer, server);
                return;
            }

            if (command.StartsWith("set-dvb-config ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetDvbConfig(command, writer, server);
                return;
            }

            if (command.StartsWith("set-otp-enabled ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetOtpEnabled(command, writer, server);
                return;
            }

            if (command.StartsWith("revoke-trusted-device ", StringComparison.OrdinalIgnoreCase))
            {
                HandleRevokeTrustedDevice(command, writer, server);
                return;
            }

            if (command.StartsWith("get-file-info ", StringComparison.OrdinalIgnoreCase))
            {
                HandleGetFileInfo(command, writer, server);
                return;
            }

            // Commandes exactes
            switch (command)
            {
                case "shutdown":
                    HandleShutdown();
                    break;

                case "get-state":
                    HandleGetState(writer, server);
                    break;

                case "get-history":
                    HandleGetHistory(writer, server);
                    break;

                case "get-report":
                    HandleGetReport(writer, server);
                    break;

                case "send-report":
                    HandleSendReport(writer, server);
                    break;

                case "get-email-enabled":
                    HandleGetEmailEnabled(writer, server);
                    break;

                case "get-logging":
                    HandleGetLogging(writer, server);
                    break;

                case "get-web-enabled":
                    HandleGetWebEnabled(writer, server);
                    break;

                case "get-web-port":
                    HandleGetWebPort(writer, server);
                    break;

                case "get-retention":
                    HandleGetRetention(writer, server);
                    break;

                case "get-dvb-config":
                    HandleGetDvbConfig(writer, server);
                    break;

                case "get-trusted-devices":
                    HandleGetTrustedDevices(writer, server);
                    break;

                case "revoke-trusted-devices":
                    HandleRevokeAllTrustedDevices(writer, server);
                    break;

                default:
                    IpcResponse.Error(writer, server, "unknown command");
                    break;
            }
        }

        // ===============================================================
        //  HANDLERS : SET
        // ===============================================================

        private void HandleSetOtpEnabled(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool enabled = parts.Length > 1 && parts[1].Equals("true", StringComparison.OrdinalIgnoreCase);

                var settings = WebServerSettings.Load();
                settings.OtpEnabled = enabled;
                settings.Save();

                Program.ReloadWebServerSettings();

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleGetTrustedDevices(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                var devices = SessionStore.GetAllTrustedDevices()
                    .Select(d => new
                    {
                        fingerprint = d.Fingerprint,
                        userAgent   = d.UserAgent,
                        createdAt   = d.CreatedAt,
                        expiresAt   = d.ExpiresAt
                    }).ToList();

                IpcResponse.Json(writer, server, devices);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleRevokeTrustedDevice(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string fingerprint = command.Substring("revoke-trusted-device ".Length).Trim();
                SessionStore.RevokeTrustedDevice(fingerprint);
                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleRevokeAllTrustedDevices(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                SessionStore.RevokeAllTrustedDevices();
                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetLogging(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool enable = parts.Length > 1 && parts[1].Equals("true", StringComparison.OrdinalIgnoreCase);

                ServiceIpcServer.ServiceLoggingEnabled = enable;
                ConfigLoader.SaveBool("LogEnabled", enable);

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetEmailEnabled(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool enable = parts.Length > 1 && parts[1].Equals("true", StringComparison.OrdinalIgnoreCase);

                ServiceIpcServer.EmailSendingEnabled = enable;
                SaveEmailSetting(enable);

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetWebEnabled(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool enable = parts.Length > 1 && parts[1].Equals("true", StringComparison.OrdinalIgnoreCase);

                var settings = WebServerSettings.Load();
                settings.Enabled = enable;
                settings.Save();

                Program.StopWebServer();
                Program.StartWebServerIfEnabled();

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetWebPort(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 2 || !int.TryParse(parts[1], out int newPort))
                {
                    IpcResponse.Error(writer, server, "invalid port");
                    return;
                }

                Program.StopWebServer();
                FirewallHelper.UpdateFirewallRule(newPort);

                var settings = WebServerSettings.Load();
                settings.Port = newPort;
                settings.Save();

                Program.StartWebServerIfEnabled();

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetWebCredentials(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 3)
                {
                    IpcResponse.Error(writer, server, "missing parameters");
                    return;
                }

                string username = parts[1];
                string password = parts[2];

                var settings = WebServerSettings.Load();
                settings.Username = username;
                settings.Password = password;
                settings.Save();

                Program.StopWebServer();
                Program.StartWebServerIfEnabled();

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetRetention(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 2 || !int.TryParse(parts[1], out int days))
                {
                    IpcResponse.Error(writer, server, "invalid retention");
                    return;
                }

                var settings = WebServerSettings.Load();
                settings.RetentionDays = days;
                settings.Save();

                Program.RestartBackupTimer();

                IpcResponse.OkWithMessage(writer, server, "Rétention mise à jour. Sauvegarde reprogrammée.");
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleSetDvbConfig(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string payload = command.Substring("set-dvb-config ".Length);
                string[] parts = payload.Split('|');

                if (parts.Length != 3)
                {
                    IpcResponse.Error(writer, server, "invalid parameters");
                    return;
                }

                // 1) Persistance dans le fichier .config
                var cfg = WebServerSettings.Load();
                cfg.DvbViewerUrl  = parts[0];
                cfg.DvbViewerUser = parts[1];
                cfg.DvbViewerPass = parts[2];
                cfg.Save();

                // 2) ? Propagation à chaud vers l'engine (sans redémarrage)
                if (Program.Engine != null)
                {
                    Program.Engine.DvbViewerUrl  = parts[0];
                    Program.Engine.DvbViewerUser = parts[1];
                    Program.Engine.DvbViewerPass = parts[2];

                    CoreLog.Write($"IPC : config DVBViewer propagée à l'engine (URL={parts[0]})");
                }
                else
                {
                    CoreLog.Write("IPC : ?? Program.Engine est null, propagation impossible");
                }

                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        // ===============================================================
        //  HANDLERS : GET
        // ===============================================================

        private void HandleGetState(StreamWriter writer, NamedPipeServerStream server)
        {
            var state = new
            {
                openFiles = _engine.GetCurrentOpenFiles(),
                lastImage = _engine.GetLastImage()
            };
            IpcResponse.Json(writer, server, state);
        }

        private void HandleGetHistory(StreamWriter writer, NamedPipeServerStream server)
        {
            IpcResponse.Json(writer, server, _engine.GetHistory());
        }

        private void HandleGetReport(StreamWriter writer, NamedPipeServerStream server)
        {
            string html = MediaMonitor.Service.Web.Reports.ReportHtmlBuilder.Build(_engine.GetHistory());
            IpcResponse.Json(writer, server, new { report = html });
        }

        private void HandleGetEmailEnabled(StreamWriter writer, NamedPipeServerStream server)
        {
            IpcResponse.Json(writer, server, new { enabled = ServiceIpcServer.EmailSendingEnabled });
        }

        private void HandleGetLogging(StreamWriter writer, NamedPipeServerStream server)
        {
            IpcResponse.Json(writer, server, new { enabled = ServiceIpcServer.ServiceLoggingEnabled });
        }

        private void HandleGetWebEnabled(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                var settings = WebServerSettings.Load();
                IpcResponse.Json(writer, server, new { enabled = settings.Enabled });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleGetWebPort(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                var settings = WebServerSettings.Load();
                IpcResponse.Json(writer, server, new { port = settings.Port });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleGetRetention(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                var settings = WebServerSettings.Load();
                IpcResponse.Json(writer, server, new { days = settings.RetentionDays });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleGetDvbConfig(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                var cfg = WebServerSettings.Load();
                IpcResponse.Json(writer, server, new
                {
                    url = cfg.DvbViewerUrl,
                    user = cfg.DvbViewerUser,
                    pass = cfg.DvbViewerPass
                });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        private void HandleGetFileInfo(string command, StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                string path = command.Substring("get-file-info".Length).Trim();

                if (string.IsNullOrWhiteSpace(path))
                {
                    IpcResponse.Error(writer, server, "empty path");
                    return;
                }

                if (!File.Exists(path))
                {
                    IpcResponse.Error(writer, server, "file not found");
                    return;
                }

                var info = FileAnalyzer.Analyze(path);
                IpcResponse.Json(writer, server, info);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        // ===============================================================
        //  HANDLERS : ACTIONS
        // ===============================================================

        private void HandleShutdown()
        {
            try
            {
                Program.StopWebServer();
                _engine.Stop();
            }
            catch { }

            Environment.Exit(0);
        }

        private void HandleSendReport(StreamWriter writer, NamedPipeServerStream server)
        {
            try
            {
                if (!ServiceIpcServer.EmailSendingEnabled)
                {
                    IpcResponse.OkWithMessage(writer, server, "email disabled");
                    return;
                }

                EmailReportSender.SendAsync(_engine.GetHistory()).Wait();
                IpcResponse.Ok(writer, server);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(writer, server, ex.Message);
            }
        }

        // ===============================================================
        //  PERSISTENCE
        // ===============================================================

        private void SaveEmailSetting(bool enabled)
        {
            ConfigLoader.SaveBool("EmailEnabled", enabled);
        }
    }
}