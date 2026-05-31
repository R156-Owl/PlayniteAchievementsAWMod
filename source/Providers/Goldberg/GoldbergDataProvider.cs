using Newtonsoft.Json;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using PlayniteAchievements.Common;
using PlayniteAchievements.Models;
using PlayniteAchievements.Models.Achievements;
using PlayniteAchievements.Providers.GooglePlay;
using PlayniteAchievements.Providers.Settings;
using PlayniteAchievements.Providers.Steam;
using PlayniteAchievements.Providers.Steam.Models;
using PlayniteAchievements.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace PlayniteAchievements.Providers.Goldberg
{
    internal class GoldbergDataProvider : IDataProvider
    {

        private GoldbergSettings _providerSettings;
        private ILogger _logger;
        private PlayniteAchievementsSettings _settings;
        private IPlayniteAPI _playniteApi;
        private string _pluginUserDataPath;
        SteamDataProvider _steamProvider;

        public GoldbergDataProvider(ILogger logger, PlayniteAchievementsSettings settings, IPlayniteAPI playniteApi, string pluginUserDataPath)
        {
            _providerSettings = ProviderRegistry.Settings<GoldbergSettings>();
            _logger = logger;
            _settings = settings;
            _playniteApi = playniteApi;
            _pluginUserDataPath = pluginUserDataPath;
            _steamProvider = new SteamDataProvider(_logger, _settings, _playniteApi, _pluginUserDataPath);
        }

        public string ProviderName => ResourceProvider.GetString("Goldberg SteamEmu");
        public string ProviderKey => "Goldberg";
        public string ProviderIconKey => "ProviderIconGoldberg";
        public string ProviderColorHex => "#0000AA";
        public bool IsCapable(Game game) => true;
        public bool IsAuthenticated => true;
        public ISessionManager AuthSession => null;
        public IProviderSettings GetSettings() => _providerSettings;

        public async Task<RebuildPayload> RefreshAsync(
            IReadOnlyList<Game> gamesToRefresh,
            Action<Game> onGameStarting,
            Func<Game, GameAchievementData, Task> onGameCompleted,
            CancellationToken cancel)
        {
            var game = gamesToRefresh;

            try
            {
                ILogger _logger = LogManager.GetLogger();
                _logger?.Info("Scanning For Goldberg Files...");


                return await ProviderRefreshExecutor.RunProviderGamesAsync(
                    gamesToRefresh, 
                    onGameStarting, 
                    async(game, cancel) => {


                        var data = await FetchGameDataAsync(game, cancel);
                        Console.WriteLine("====================================================================================================" + data.GameName);

                        return new ProviderRefreshExecutor.ProviderGameResult { Data = data };
                    }, 
                    onGameCompleted, 
                    isAuthRequiredException: _ => false, 
                    onGameError: (game, ex, consecutiveErrors) => { 
                    
                    },
                    delayBetweenGamesAsync: (i, cancel) => Task.CompletedTask,
                    delayAfterErrorAsync: (i, cancel) => Task.CompletedTask,
                    cancel: cancel
                );

                
            }
            catch(Exception e)
            {
                throw new Exception("Unknown Error", e);
            }
        }

        private async Task<GameAchievementData> FetchGameDataAsync(Game game, CancellationToken cancel)
        {

            string appId = Regex.Match(game.Name, @"^.*\[(?<id>\d+)\].*$").Groups["id"].Value;
            Console.WriteLine(game.Name + " ====== " +  appId);

            Game placeholder = new Game
            {
                GameId = appId,
                PluginId = Guid.Parse("cb91decb-cc70-49f2-8a4d-2d8d8ae23d9d")
            };


            var tokenResolution = await this._steamProvider._scanner._tokenResolver.ResolveAsync(cancel).ConfigureAwait(false);
            var steamUserId = tokenResolution.UserId?.Trim();

            GameAchievementData achievements = await this._steamProvider._scanner.FetchGameDataAsync(placeholder, steamUserId, tokenResolution.Token, cancel);

            return PatchWithGoldbergAchievements(game, achievements, appId);
        }

        GameAchievementData PatchWithGoldbergAchievements(Game game, GameAchievementData achievements, string appId)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Goldberg SteamEmu Saves", appId, "achievements.json");

            if(File.Exists(path))
            {
                string localJson = File.ReadAllText(path);
                Dictionary<string, GoldbergStatus> localStates = JsonConvert.DeserializeObject<Dictionary<string, GoldbergStatus>>(localJson);

                for(int i = 0; i < achievements.Achievements.Count; i++)
                {
                    if (localStates.TryGetValue(achievements.Achievements[i].ApiName, out var status))
                    {
                        if(status.EarnedTime > 0)
                        {
                            achievements.Achievements[i].UnlockTimeUtc = DateTimeOffset.FromUnixTimeSeconds(status.EarnedTime).UtcDateTime;
                            achievements.Achievements[i].Unlocked = true;
                        }
                        else
                        {
                            achievements.Achievements[i].UnlockTimeUtc = null;
                            achievements.Achievements[i].Unlocked = false;
                        }
                        

                    }
                }
            }
            achievements.ProviderKey = this.ProviderKey;
            achievements.PlayniteGameId = game.Id;

            if(string.IsNullOrEmpty(game.Icon))
            {
                var steamMetadataPlugin = _playniteApi.Addons.Plugins
                    .OfType<MetadataPlugin>()
                    .FirstOrDefault(p => p.Name == "Steam" || p.Name == "Universal Steam Metadata");

                if(steamMetadataPlugin != null)
                {
                    var options = new MetadataRequestOptions(game, false);

                    using (var provider = steamMetadataPlugin.GetMetadataProvider(options))
                    {
                        var fieldArgs = new GetMetadataFieldArgs();
                        var iconMetadataFile = provider.GetIcon(fieldArgs);

                        if(iconMetadataFile != null)
                        {
                            var tempPath = Path.Combine(Path.GetTempPath(), iconMetadataFile.FileName);
                            File.WriteAllBytes(tempPath, iconMetadataFile.Content);
                            string iconId = _playniteApi.Database.AddFile(tempPath, game.Id);
                            File.Delete(tempPath);
                            game.Icon = iconId;
                            _playniteApi.Database.Games.Update(game);
                        }
                    }

                }
            }

            return achievements;

        }

        public void ApplySettings(IProviderSettings settings)
        {
            if (settings is GoldbergSettings goldbergSettings)
            {
                _providerSettings.CopyFrom(goldbergSettings);
            }
        }

        public ProviderSettingsViewBase CreateSettingsView() => null;


    }
}

public class GoldbergStatus
{
    [JsonProperty("earned")]
    public bool Earned { get; set; }

    [JsonProperty("earned_time")]
    public long EarnedTime { get; set; }
}
