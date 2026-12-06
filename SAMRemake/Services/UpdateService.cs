using System;
using System.IO;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace SAMRemake.Services
{
    /// <summary>
    /// Checks GitHub releases for a newer version and downloads it in the background.
    /// Only does anything for installed copies; a portable exe built from source never updates itself.
    /// </summary>
    public sealed class UpdateService
    {
        public const string RepoUrl = "https://github.com/cbevss/better-achievement-manager";

        private readonly UpdateManager _manager;
        private VelopackAsset _ready;

        public UpdateService()
        {
            try
            {
                // BAM_UPDATE_SOURCE points at a local folder of packages, for testing updates without publishing.
                var local = Environment.GetEnvironmentVariable("BAM_UPDATE_SOURCE");
                IUpdateSource source = string.IsNullOrEmpty(local) == false && Directory.Exists(local)
                    ? new SimpleFileSource(new DirectoryInfo(local))
                    : new GithubSource(RepoUrl, null, false);
                _manager = new UpdateManager(source);
            }
            catch
            {
                _manager = null;
            }
        }

        public bool IsInstalled => _manager?.IsInstalled == true;

        public string CurrentVersion => _manager?.CurrentVersion?.ToString();

        public string ReadyVersion => _ready?.Version?.ToString();

        /// <summary>Returns the version that's downloaded and ready to apply, or null if there's nothing new.</summary>
        public async Task<string> CheckAndDownloadAsync()
        {
            if (IsInstalled == false)
            {
                return null;
            }

            try
            {
                var pending = _manager.UpdatePendingRestart;
                if (pending != null)
                {
                    _ready = pending;
                    return ReadyVersion;
                }

                var update = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
                if (update == null)
                {
                    return null;
                }

                await _manager.DownloadUpdatesAsync(update).ConfigureAwait(false);
                _ready = update.TargetFullRelease;
                return ReadyVersion;
            }
            catch
            {
                // No network, GitHub rate limit, etc. Try again next launch.
                return null;
            }
        }

        public void RestartIntoUpdate()
        {
            if (_ready != null)
            {
                _manager.ApplyUpdatesAndRestart(_ready);
            }
        }

        /// <summary>Called on exit: if an update is downloaded, apply it quietly after the app closes.</summary>
        public void ApplyOnExit()
        {
            if (_ready == null)
            {
                return;
            }

            try
            {
                _manager.WaitExitThenApplyUpdates(_ready, true, false, Array.Empty<string>());
            }
            catch
            {
            }
        }
    }
}
