using System;
using System.Collections.Generic;
using System.Threading;
using Nox.Avatars.Runtime.Network;
using Cysharp.Threading.Tasks;
using Nox.Avatar;
using Nox.CCK.Avatars;
using Nox.CCK.Language;
using Nox.CCK.Mods.Cores;
using Nox.CCK.Mods.Events;
using Nox.CCK.Mods.Initializers;
using Nox.Assets;
using Nox.CCK.Network.Assets;
using Nox.CCK.Utils;
using Nox.Controllers;
using Nox.Network;
using Nox.Network.Assets;
using Nox.Search;
using Nox.Settings;
using Nox.Tables;
using Nox.Users;
using UnityEngine;
using UnityEngine.Events;
using Nox.Avatars.Runtime.Settings;
using Nox.Avatars.Runtime.Commands;
using SettingsHandler = Nox.Settings.IHandler;
using Nox.CCK.Audio;
using Logger = Nox.CCK.Utils.Logger;

namespace Nox.Avatars.Runtime {
	public class Main : IMainModInitializer, IAvatarAPI {
		public static Main Instance;
		public IMainModCoreAPI CoreAPI;
		public Network.Network Network;
		private Search.Search _search;
		private LanguagePack _lang;
		private SettingsHandler[] _settings = Array.Empty<SettingsHandler>();
		private AvatarCommands _commands;
		private EventSubscription[] _events = Array.Empty<EventSubscription>();
		private CancellationTokenSource _avatarCacheContext;

		public static INetworkAPI NetworkAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("network")
					   ?.GetInstance<INetworkAPI>();

		/// <summary>Generic asset pipeline, shared with every other asset type.</summary>
		public static IAssetsAPI AssetsAPI
			=> Instance == null
				? null
				: Instance.CoreAPI.ModAPI
					.GetMod("assets")
					?.GetInstance<IAssetsAPI>();

		/// <summary>
		/// Shared asset cache. Owned by the <c>assets</c> mod so every asset kind (avatars, worlds,
		/// mods...) uses the same files, progress and events.
		/// </summary>
		public static IAssetCacheAPI AssetsCache
			=> Instance == null
				? null
				: Instance.CoreAPI.ModAPI
					.GetMod("assets")
					?.GetInstance<IAssetCacheAPI>();

		static internal ISearchAPI SearchAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("search")
					   ?.GetInstance<ISearchAPI>();

		public static IUserAPI UserAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("users")
					   ?.GetInstance<IUserAPI>();

		internal ITableAPI TableAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("tables")
					   ?.GetInstance<ITableAPI>();

		internal IControllerAPI ControllerAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("controllers")
					   ?.GetInstance<IControllerAPI>();

		/// <summary>
		/// Avatar audio channel. Routes every (non-voice) AudioSource of an avatar
		/// through its own dedicated mixer track so avatar volume is controllable.
		/// </summary>
		static internal ChannelRegister AvatarRegister;

		internal ISettingAPI SettingAPI
			=> Instance.CoreAPI.ModAPI
					   .GetMod("settings")
					   ?.GetInstance<ISettingAPI>();

		public void OnInitializeMain(IMainModCoreAPI api) {
			Instance = this;
			CoreAPI = api;

			api.LoggerAPI.LogDebug("Initialized");
			_lang = CoreAPI.AssetAPI.GetAsset<LanguagePack>("lang.asset");
			LanguageManager.AddPack(_lang);

			AvatarSetup.OnCheckRequest = OnCheckRequest;

			Network = new Network.Network();
			_search = new Search.Search();

			// Register avatar volume channel, protected from removal.
			AvatarRegister = new ChannelRegister("avatar", new[] { "general" }, api);

			_settings = new SettingsHandler[] {
				new AvatarQueueSizeSetting(),
				new ReloadControllerAvatarSetting(),
				new ParametersSaveSetting()
			};

			foreach (var setting in _settings)
				SettingAPI?.Add(setting);

			_commands = new AvatarCommands();

			_events = new EventSubscription[] {
				api.EventAPI.Subscribe("user_update", OnUserUpdate),
			};

			var user = api.ModAPI.GetMod("users")
				?.GetInstance<IUserAPI>()?.Current;

			if (user != null)
				CacheAvatar(user);
		}

		private bool OnCheckRequest(IAvatarDescriptor descriptor) {
			var valid = true;
			CoreAPI.EventAPI.Emit("avatar_check_request", descriptor, new Action<object[]>(OnCallback));
			return valid;

			void OnCallback(object[] args) {
				if (args.Length > 0 && args[0] is false) valid = false;
			}
		}

		public void OnDisposeMain() {
			_commands?.Dispose();
			_commands = null;

			foreach (var ev in _events)
				CoreAPI.EventAPI.Unsubscribe(ev);
			_events = Array.Empty<EventSubscription>();

			_avatarCacheContext?.Cancel();
			_avatarCacheContext?.Dispose();
			_avatarCacheContext = null;

			foreach (var setting in _settings)
				SettingAPI?.Remove(setting.Path);
			_settings = Array.Empty<SettingsHandler>();

			AvatarSetup.OnCheckRequest = null;
			LanguageManager.RemovePack(_lang);
			AvatarRegister?.Dispose();
			AvatarRegister = null;
			_search?.Dispose();
			_search = null;
			Network = null;
			CoreAPI = null;
			Instance = null;
		}

		/// <summary>
		/// Charge un avatar de secours depuis le bundle nox.avatars, en privilégiant
		/// l'entrée de cache configurée (config "avatar.&lt;key&gt;").
		/// Un chemin absent du bundle est signalé explicitement : un null silencieux
		/// fait retomber tous les appelants sur l'avatar d'erreur sans cause lisible.
		/// </summary>
		private async UniTask<IRuntimeAvatar> LoadBundleAvatar(string path, string configKey, Dictionary<string, object> arguments, Action<float> progress, CancellationToken token) {
			IRuntimeAvatar runtime = null;

			if (!string.IsNullOrEmpty(configKey)) {
				var config = Config.Load();
				var custom = config.Get<string>(new[] { "avatar", configKey });

				if (!string.IsNullOrEmpty(custom))
					runtime = await AvatarLoader.LoadFromCache(custom, arguments, progress, token);

				if (runtime != null)
					return runtime;
			}

			runtime = await AvatarLoader.LoadFromAssets(path, arguments, progress, token);
			if (runtime == null)
				Logger.LogError(
					$"Bundled avatar '{path}' is missing from the nox.avatars bundle "
					+ $"and no 'avatar.{configKey}' cache entry is configured."
				);

			return runtime;
		}

		public async UniTask<IRuntimeAvatar> LoadLoading(Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default) {
			var runtimeAvatar = await LoadBundleAvatar("prefabs/loading.prefab", "loading", arguments, progress, token);
			runtimeAvatar ??= await LoadError(arguments, progress, token);
			return runtimeAvatar;
		}

		public async UniTask<IRuntimeAvatar> LoadDefault(Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default) {
			var runtimeAvatar = await LoadBundleAvatar("prefabs/default.prefab", "default", arguments, progress, token);
			runtimeAvatar ??= await LoadError(arguments, progress, token);
			return runtimeAvatar;
		}

		public async UniTask<IRuntimeAvatar> LoadError(Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default)
			=> await LoadBundleAvatar("prefabs/error.prefab", "error", arguments, progress, token);

		public async UniTask<IRuntimeAvatar> LoadFromPath(string path, Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default)
			=> await AvatarLoader.LoadFromPath(path, arguments, progress, token)
				?? await LoadError(arguments, progress, token);

		public async UniTask<IRuntimeAvatar> LoadFromAssets(ResourceIdentifier path, Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default)
			=> await AvatarLoader.LoadFromAssets(path, arguments, progress, token)
				?? await LoadError(arguments, progress, token);

		public async UniTask<IRuntimeAvatar> LoadFromCache(string hash, Dictionary<string, object> arguments = null, Action<float> progress = null, CancellationToken token = default)
			=> await AvatarLoader.LoadFromCache(hash, arguments, progress, token)
				?? await LoadError(arguments, progress, token);

		public async UniTask<IAvatar> Fetch(Identifier identifier, CancellationToken token = default)
			=> await Network.Fetch(identifier, token);

		public ISearchRequest MakeSearchRequest()
			=> new SearchRequest();

		public async UniTask<IAvatar> Create(ICreateAvatarRequest data, string server)
			=> await Network.Create(AvatarCreateRequest.From(data), server);

		public async UniTask<IAvatar> Update(Identifier identifier, IUpdateAvatarRequest form)
			=> await Network.Update(identifier, AvatarUpdateRequest.From(form));

		public async UniTask<bool> Delete(Identifier identifier)
			=> await Network.Delete(identifier);

		public async UniTask<IAssetFile> ResolveBundle(Identifier identifier, CancellationToken token = default)
			=> await Network.ResolveBundle(identifier, token);

		public async UniTask<bool> AddImage(Identifier identifier, Texture2D texture, Action<float> onProgress = null)
			=> await Network.AddImage(identifier, texture, onProgress);

		/// <summary>
		/// Downloads a cache entry into the shared cache. A <see cref="IdentifierCache"/> entry carries
		/// the bundle identity, so a file still being analyzed is waited for instead of failing.
		/// </summary>
		public ICaching DownloadToCache(ICacheEntry entry, UnityAction<float> progress = null, CancellationToken token = default)
			=> AssetsCache?.Download(entry, progress, token);

		public ICaching GetDownload(string url, string hash)
			=> AssetsCache?.GetDownload(url, hash);

		public void RemoveFromCache(string hash)
			=> AssetsCache?.Clear(hash);

		public bool HasInCache(string hash)
			=> AssetsCache?.Has(hash) == true;

		public async UniTask<IFavorites> AddFavorite(Identifier identifier)
			=> await Network.AddFavorite(identifier);

		public async UniTask<IFavorites> RemoveFavorite(Identifier identifier)
			=> await Network.RemoveFavorite(identifier);

		public async UniTask<IFavorites> GetFavorites()
			=> await Network.FetchFavorites();

		public async UniTask<ISearchResponse> Search(ISearchRequest data)
			=> await Network.Search(SearchRequest.From(data));

		#region Local Avatar Cache

		/// <summary>
		/// Keeps the avatar of the session in the configuration. Without a session there is no account to read, so
		/// the local player falls back on that entry to spawn with its avatar instead of staying on the loading one.
		/// </summary>
		private void OnUserUpdate(EventData context) {
			if (!context.TryGet<ICurrentUser>(0, out var user) || user == null)
				return;
			CacheAvatar(user);
		}

		private static void ClearAvatarConfig() {
			var config = Config.Load();
			config.Remove("avatar.hash");
			config.Remove("avatar.id");
			config.Save();
		}

		/// <summary>
		/// Starts a caching pass for the avatar of <paramref name="user"/> and cancels the previous one: an avatar
		/// changed while the former is still being resolved or downloaded must not be saved over the new one.
		/// </summary>
		private void CacheAvatar(ICurrentUser user) {
			_avatarCacheContext?.Cancel();
			_avatarCacheContext?.Dispose();
			_avatarCacheContext = new CancellationTokenSource();
			CacheAvatarAsync(user, _avatarCacheContext.Token).Forget();
		}

		private async UniTask CacheAvatarAsync(ICurrentUser user, CancellationToken token) {
			var identifier = user.Avatar;
			if (!identifier.IsValid()) {
				ClearAvatarConfig();
				return;
			}

			var id     = identifier.ToString(user.Server);
			var config = Config.Load();

			// The entry is already the current avatar and its bundle is still cached: nothing to resolve, and no
			// network call for a user update that only touched the presence or the display.
			if (config.Get<string>(new[] { "avatar", "id" }) == id
				&& HasInCache(config.Get<string>(new[] { "avatar", "hash" })))
				return;

			IAssetFile asset;
			try {
				asset = await ResolveBundle(identifier, token);
			} catch (OperationCanceledException) {
				return;
			} catch (Exception e) {
				CoreAPI.LoggerAPI.LogWarning($"[Avatar] Failed to resolve the bundle of avatar '{identifier}': {e.Message}");
				return;
			}

			if (token.IsCancellationRequested)
				return;

			if (asset == null || string.IsNullOrEmpty(asset.Url)) {
				CoreAPI.LoggerAPI.LogWarning($"[Avatar] No compatible bundle for avatar '{identifier}'.");
				return;
			}

			var hash = asset.CacheKey();
			if (string.IsNullOrEmpty(hash)) {
				CoreAPI.LoggerAPI.LogWarning($"[Avatar] The bundle of avatar '{identifier}' carries no hash.");
				return;
			}

			if (!HasInCache(hash)) {
				try {
					// A download already running for that bundle is reused by the shared cache, so switching between two
					// users sharing the same avatar does not download it twice.
					await DownloadToCache(new IdentifierCache(identifier, asset), token: token).Start();
				} catch (OperationCanceledException) {
					return;
				} catch (Exception e) {
					CoreAPI.LoggerAPI.LogWarning($"[Avatar] Pre-download failed for avatar '{identifier}': {e.Message}");
					return;
				}

				if (!HasInCache(hash)) {
					CoreAPI.LoggerAPI.LogWarning($"[Avatar] Pre-download of avatar '{identifier}' completed but hash '{hash}' not found in cache.");
					return;
				}
			}

			if (token.IsCancellationRequested)
				return;

			config = Config.Load();
			config.Set("avatar.hash", hash);
			config.Set("avatar.id", id);
			config.Save();
		}

		#endregion
	}
}
