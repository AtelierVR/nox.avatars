using System;
using Nox.Avatars.Runtime.client;
using Nox.Avatars.Runtime.radial;
using Nox.Avatars.Runtime.widget;
using Cysharp.Threading.Tasks;
using Nox.CCK.Mods.Cores;
using Nox.CCK.Mods.Events;
using Nox.CCK.Mods.Initializers;
using Nox.UI;
using Nox.Controllers;
using Nox.Avatars.Controllers;
using UnityEngine.Events;
using Nox.UI.Declarative;
using Nox.UI.Widgets;

namespace Nox.Avatars.Runtime {

	public class Client : IClientModInitializer {
		/// <summary>
		/// Avatar runtime actuellement porté par le contrôleur local (peut être null).
		/// </summary>
		public static IRuntimeAvatar CurrentAvatar
			=> ControllerAPI?.Current is IControllerAvatar c
				? c.GetAvatar()
				: null;

		/// <summary>
		/// Levé quand l'avatar courant du contrôleur change (avec le nouvel avatar runtime).
		/// </summary>
		public static readonly UnityEvent<IRuntimeAvatar> AvatarChanged = new();

		internal static IUiAPI UiAPI
			=> Main.Instance.CoreAPI.ModAPI
				   .GetMod("ui")
				   ?.GetInstance<IUiAPI>();

		internal static IControllerAPI ControllerAPI
			=> Main.Instance.CoreAPI.ModAPI
				   .GetMod("controllers")
				   ?.GetInstance<IControllerAPI>();

		public static T GetAsset<T>(string path)
			where T : UnityEngine.Object
			=> Main.Instance.CoreAPI.AssetAPI.GetAsset<T>(path);

		public static UniTask<T> GetAssetAsync<T>(string path)
			where T : UnityEngine.Object
			=> Main.Instance.CoreAPI.AssetAPI.GetAssetAsync<T>(path);

		private EventSubscription[] _events = Array.Empty<EventSubscription>();
		private uint[] _documents = Array.Empty<uint>();

		internal IWidgetGenerator AvatarWidgetGenerator;


		internal static Client Instance;
		internal IClientModCoreAPI CoreAPI;

		public void OnInitializeClient(IClientModCoreAPI api) {
			Instance = this;
			CoreAPI = api;

			_events = new[] {
				CoreAPI.EventAPI.Subscribe("controller_avatar_changed", OnControllerAvatarChanged),
				CoreAPI.EventAPI.Subscribe("user_update", OnUserUpdate),
				CoreAPI.EventAPI.Subscribe("radial_goto", OnRadialGoto)
			};

			var documents = UiAPI?.Documents;
			if (documents != null) {
				AvatarWidgetGenerator = AvatarWidget.Generator();
				_documents = new[] {
					documents.Register(new DocumentGenerator(AvatarDocument.Create)),
					documents.Register(AvatarWidgetGenerator)
				};
			}
		}

		private void OnControllerAvatarChanged(EventData context) {
			if (!context.TryGet(1, out IRuntimeAvatar runtime))
				return;
			AvatarChanged?.Invoke(runtime);
			AvatarWidgetGenerator?.Changed.Invoke();
		}

		/// <summary>
		/// The tile only exists while an avatar is loaded, which needs a session: like the home widget, the generator
		/// is asked again when the current user changes, so the tile is added on login and removed on logout instead
		/// of staying on "No avatar".
		/// </summary>
		private void OnUserUpdate(EventData context)
			=> AvatarWidgetGenerator?.Changed.Invoke();

		private void OnRadialGoto(EventData context) {
			if (!context.TryGet(0, out int mid)) return;
			if (!context.TryGet(1, out string path)) return;
			var page = AvatarRadialPage.Create(path);
			if (page == null) return;
			Main.Instance.CoreAPI.EventAPI.Emit("radial_display", mid, page);
		}

		public void OnDisposeClient() {
			foreach (var document in _documents)
				UiAPI?.Documents?.Unregister(document);
			foreach (var e in _events)
				CoreAPI.EventAPI.Unsubscribe(e);
			_events = Array.Empty<EventSubscription>();
			CoreAPI = null;
			Instance = null;
		}
	}

}
