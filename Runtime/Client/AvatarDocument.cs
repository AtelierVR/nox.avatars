using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Nox.Assets;
using Nox.Avatars.Controllers;
using Nox.CCK.Convertors;
using Nox.CCK.Mods.Events;
using Nox.CCK.Network.Assets;
using Nox.CCK.Users;
using Nox.CCK.Utils;
using Nox.Network.Assets;
using Nox.UI.Declarative;
using Nox.UI.Declarative.Layouts;
using UnityEngine;

namespace Nox.Avatars.Runtime.client {
	public sealed class AvatarDocument : UiDocument {
		internal AvatarDocument(IContext context) : base(context) { }

		public static string GetStaticKey()
			=> "avatar";

		public override string Path
			=> GetStaticKey();

		private const float SideWidth = 420f;

		private IContext _context;
		private Dictionary<string, object> _arguments = new();
		private Identifier         _identifier;
		private bool               _loading;
		private bool               _error;
		private bool               _busy;
		private bool               _isFavorite;
		private bool               _favoriteKnown;
		private bool               _favoriteHover;
		private bool               _cacheHover;
		private bool               _subscribed;
		private bool               _selecting;
		private float              _selectProgress;
		private bool               _cacheRunning;
		private float              _cacheProgress;
		private int                _fetchToken;

		private EventSubscription[] _events = Array.Empty<EventSubscription>();

		public IAvatar    Avatar { get; private set; }

		public IAssetFile Asset { get; private set; }

		public override UiNode Render(IContext context) {
			_context = context;
			Subscribe();
			ApplyArguments(context);

			return Ui.Row(
				Ui.Props(
					("gap", "@dimen/gap-xl"),
					("width", "fill"),
					("height", "fill")
				),
				ProfileColumn(),
				AboutColumn()
			);
		}

		#region Lifecycle

		public override void Dispose() {
			Unsubscribe();
			_context = null;
			Avatar   = null;
			Asset    = null;
		}

		private void Subscribe() {
			if (_subscribed)
				return;

			var events = Main.Instance?.CoreAPI?.EventAPI;
			if (events == null)
				return;

			_subscribed = true;
			_events = new[] {
				events.Subscribe("asset_cache_added", OnCacheChanged),
				events.Subscribe("asset_cache_download", OnCacheProgress),
				events.Subscribe("asset_cache_removed", OnCacheChanged),
				events.Subscribe("controller_avatar_changed", OnAvatarChanged)
			};
		}

		private void Unsubscribe() {
			var events = Main.Instance?.CoreAPI?.EventAPI;

			if (events != null)
				foreach (var subscription in _events)
					events.Unsubscribe(subscription);

			_events     = Array.Empty<EventSubscription>();
			_subscribed = false;
		}

    private void ApplyArguments(IContext context) {
      var arguments = context.Arguments;

      if (ReferenceEquals(_arguments, arguments))
        return;

      _arguments     = arguments;
      Avatar         = null;
      Asset          = null;
      _error         = false;
      _loading       = false;
      _favoriteKnown = false;
      _isFavorite    = false;
      _favoriteHover = false;
      _cacheHover    = false;
      _selecting     = false;
      _selectProgress = 0f;
      _cacheRunning   = false;
      _cacheProgress  = 0f;

      Identifier? identifier = null;

      if (context.Has("avatar")) {
        var avatar = context.Get<IAvatar>("avatar");

        _identifier = avatar.Identifier;
        Avatar      = avatar;
        Asset       = context.Get<IAssetFile>("asset");
      } else if (context.Has("identifier"))
        identifier = context.Get<object>("identifier") switch {
          string raw => Identifier.Parse(raw),
          Identifier parsed => parsed,
          _ => (Identifier?)null
        };
      else if (context.Has("id"))
        identifier = new Identifier("a", context.Get<uint>("id"), null, context.Get<string>("server"));
			if (identifier.HasValue) {
				_identifier = identifier.Value;
				Fetch();
			} else if (Avatar != null) {
				LoadFavorite().Forget();
				if (Asset == null)
					FetchAsset().Forget();
			} else {
				_error = true;
			}
		}

		private static bool Get<T>(object[] arguments, int index, out T value) {
			if (arguments.Length > index && arguments[index] is T typed) {
				value = typed;
				return true;
			}

			value = default;
			return false;
		}

		private void Fetch() {
			var identifier = _identifier;
			var token      = ++_fetchToken;

			if (Avatar == null) {
				_loading = true;
				_error   = false;
			}

			Invalidate();
			FetchAsync(identifier, token).Forget();
		}

		private async UniTaskVoid FetchAsync(Identifier identifier, int token) {
			var avatar = Main.Instance != null
				? await Main.Instance.Fetch(identifier)
				: null;

			if (token != _fetchToken)
				return;

			var asset = Main.Instance != null
				? await Main.Instance.ResolveBundle(identifier)
				: null;

			if (token != _fetchToken)
				return;

			_loading = false;
			_error   = avatar == null;

			if (avatar != null)
				Avatar = avatar;

			Asset          = asset;
			_favoriteKnown = false;
			Invalidate();
			LoadFavorite().Forget();
		}

		private async UniTaskVoid FetchAsset() {
			var identifier = _identifier;
			var token      = _fetchToken;
			var asset      = Main.Instance != null
				? await Main.Instance.ResolveBundle(identifier)
				: null;

			if (token != _fetchToken)
				return;

			Asset = asset;
			Invalidate();
		}

		private async UniTaskVoid LoadFavorite() {
			var avatar = Avatar;
			if (avatar == null || Main.Instance?.Network == null)
				return;

			var group     = await Main.Instance.Network.FindFavoriteGroup(avatar.Identifier);
			var favorite  = group != null;

			if (_favoriteKnown && favorite == _isFavorite)
				return;

			_isFavorite    = favorite;
			_favoriteKnown = true;
			Invalidate();
		}

		private void OnCacheChanged(EventData context)
			=> Invalidate();

		private void OnCacheProgress(EventData context) {
			if (Asset == null)
				return;

			if (!context.TryGet(1, out string hash) || hash != Asset.CacheKey())
				return;

			var running = context.TryGet(2, out bool flag) && flag;
			var progress = 0f;

			if (running)
				context.TryGet(3, out progress);

			_cacheProgress = progress;

			if (running == _cacheRunning)
				return;

			_cacheRunning = running;
			Invalidate();
		}

		private void OnAvatarChanged(EventData context)
			=> Invalidate();

		#endregion

		#region Layout

		private UiNode ProfileColumn()
			=> this.UseMemo(
				() => {
					var props = UiLayout.FluidSurface();
					props["width"]   = SideWidth;
					props["height"]  = "fill";
					props["padding"] = 0;
					props["gap"]     = 0;
					props["align"]   = "top-left";

					return Ui.Column(
						props,
						UiLayout.Profile(
							Avatar?.BestImage(1f)?.Url,
							null,
							TitleNode(),
							IdentifierNode()
						)
					);
				},
				Avatar,
				_loading,
				_error
			);

		private UiNode AboutColumn() {
			var boxes = new List<UiNode>(2);

			if (Avatar != null)
				boxes.Add(ActionsBox());

			if (Avatar != null && !string.IsNullOrEmpty(Description()))
				boxes.Add(DescriptionBox());

			var body = boxes.Count == 0
				? UiLayout.Body()
				: UiLayout.Body(
					Ui.Column(
						Ui.Props(
							("width", "fill"),
							("height", "auto"),
							("gap", "@dimen/gap-lg"),
							("align", "top-left")
						),
						boxes.ToArray()
					)
				);

			return UiLayout.Card(
				1f,
				UiLayout.Header(HeaderTitleNode(), "icons/avatar.png"),
				body
			);
		}

		private UiNode TitleNode() {
			if (Avatar == null)
				return Ui.Text(
					StateLabel(),
					Ui.Props(
						("style", UiLayout.TITLE_STYLE),
						("size", 36),
						("align", "middle-center"),
						("width", "fill")
					)
				);

			var node = Ui.Text(
				"@localizations/avatar.title",
				Ui.Props(
					("style", UiLayout.TITLE_STYLE),
					("size", 36),
					("align", "middle-center"),
					("width", "fill")
				)
			);
			node.Props["args"] = new object[] { Avatar.Title?.Resolve() };
			return node;
		}

		private UiNode IdentifierNode() {
			if (Avatar == null)
				return Ui.Text(
					StateLabel(),
					Ui.Props(
						("style", UiLayout.CAPTION_STYLE),
						("align", "middle-center"),
						("width", "fill")
					)
				);

			var node = Ui.Text(
				"@localizations/avatar.identifier",
				Ui.Props(
					("style", UiLayout.CAPTION_STYLE),
					("align", "middle-center"),
					("width", "fill")
				)
			);
			node.Props["args"] = new object[] {
				Avatar.Identifier.ToString(),
				Avatar.Id.ToString(),
				Avatar.Server
			};
			return node;
		}

		private UiNode HeaderTitleNode() {
			var node = Ui.Text(
				Avatar == null ? StateLabel() : "@localizations/avatar.about.title",
				Ui.Props(("style", UiLayout.TITLE_STYLE))
			);

			if (Avatar != null)
				node.Props["args"] = new object[] {
					Avatar.Title?.Resolve() ?? Avatar.Identifier.ToString()
				};

			return node;
		}

		private string StateLabel()
			=> _loading || (Avatar == null && !_error)
				? "@localizations/avatar.loading"
				: "@localizations/avatar.error";

		private string Description()
			=> Avatar?.Description?.Resolve();

		#endregion

		#region Actions

		private bool IsCurrent {
			get {
				var controller = Main.Instance?.ControllerAPI?.Current;

				return controller is IControllerAvatar avatar
					&& Avatar != null
					&& avatar.GetAvatar() is IRuntimeAvatar runtime
					&& runtime.Identifier.Equals(Avatar.Identifier);
			}
		}

		private UiNode ActionsBox()
			=> Ui.Column(
				Ui.Props(
					("style", UiLayout.BOX_STYLE),
					("width", "fill"),
					("height", "auto"),
					("align", "top-left")
				),
				Ui.Text(
					"@localizations/avatar.about.actions",
					Ui.Props(
						("style", UiLayout.CAPTION_STYLE),
						("color", "@color/text-strong")
					)
				),
				Ui.Element(
					"grid",
					Ui.Props(
						("width", "fill"),
						("height", "auto"),
						("gap", "@dimen/gap"),
						("cell", new Vector2(150f, 100f)),
						("align", "upper-center")
					),
					new List<UiNode>(3) {
						SelectTile(),
						CacheTile(),
						FavoriteTile()
					}
				)
			);

		private UiNode SelectTile() {
			var current = IsCurrent;

			return UiLayout.ActionTile(
				current ? "icons/selected.png" : "icons/select.png",
				"@localizations/avatar.select",
				() => SelectAsync().Forget(),
				Asset == null || current || _busy,
				progress: _selecting ? new Func<float>(() => _selectProgress) : null
			);
		}

		private UiNode CacheTile()
			=> UiLayout.ActionTile(
				"icons/cache" + CacheState + ".png",
				"@localizations/avatar.cache." + CacheLabel,
				OnCachePressed,
				Asset == null,
				() => SetCacheHover(true),
				() => SetCacheHover(false),
				new Func<float>(() => _cacheRunning ? _cacheProgress : 0f)
			);

		private UiNode FavoriteTile() {
			var icon = _favoriteHover
				? _isFavorite ? "icons/bookmark_remove.png" : "icons/bookmark_add.png"
				: _isFavorite ? "icons/bookmark_star.png" : "icons/bookmark.png";

			var label = _favoriteHover
				? _isFavorite ? "@localizations/avatar.favorite.remove" : "@localizations/avatar.favorite.add"
				: _isFavorite ? "@localizations/avatar.favorite.star" : "@localizations/avatar.favorite.none";

			return UiLayout.ActionTile(
				icon,
				label,
				() => FavoriteAsync().Forget(),
				_busy,
				() => SetFavoriteHover(true),
				() => SetFavoriteHover(false)
			);
		}

		private void SetCacheHover(bool value) {
			if (_cacheHover == value)
				return;

			_cacheHover = value;
			Invalidate();
		}

		private void SetFavoriteHover(bool value) {
			if (_favoriteHover == value)
				return;

			_favoriteHover = value;
			Invalidate();
		}

		private async UniTaskVoid SelectAsync() {
			var avatar = Avatar;
			if (avatar == null || _busy || IsCurrent)
				return;

			var controller = Main.Instance?.ControllerAPI?.Current;

			if (controller is not IControllerAvatar target)
				return;

			_busy          = true;
			_selecting     = true;
			_selectProgress = 0f;
			Invalidate();

			try {
				var identifier = avatar.Identifier;
				await UniTask.WhenAll(
					Main.UserAPI.UpdateCurrent(new UpdateCurrentRequest { Avatar = identifier }),
					target.SetAvatar(identifier, (_, progress) => _selectProgress = progress)
				);
			} finally {
				_busy           = false;
				_selecting      = false;
				_selectProgress = 0f;
				Invalidate();
			}
		}

		private async UniTaskVoid FavoriteAsync() {
			var avatar = Avatar;
			if (avatar == null || _busy || Main.Instance == null)
				return;

			_busy = true;
			Invalidate();

			try {
				var favorites = _isFavorite
					? await Main.Instance.RemoveFavorite(avatar.Identifier)
					: await Main.Instance.AddFavorite(avatar.Identifier);

				_isFavorite = favorites?.Values != null
					&& Array.Exists(favorites.Values, value => value.Equals(avatar.Identifier));
				_favoriteKnown = true;
				_favoriteHover = false;
			} finally {
				_busy = false;
				Invalidate();
			}
		}

		#endregion

		#region Cache

		private bool InCache
			=> Asset != null && Main.Instance != null && Main.Instance.HasInCache(Asset.CacheKey());

		private ICaching Download
			=> Asset != null && Main.Instance != null
				? Main.Instance.GetDownload(Asset.Url, Asset.CacheKey())
				: null;

		private bool Downloading
			=> Download is { IsRunning: true };

		private int CacheState {
			get {
				var state = ((InCache ? 1 : 0) << 2)
					| ((Downloading ? 1 : 0) << 1)
					| (_cacheHover ? 1 : 0);

				return state > 5
					? state - 4
					: state;
			}
		}

		private string CacheLabel
			=> CacheState switch {
				0 => "none",
				1 => "add",
				2 => "downloading",
				3 => "cancel",
				4 => "downloaded",
				5 => "remove",
				_ => "none"
			};

		private void OnCachePressed() {
			if (Asset == null || Main.Instance == null)
				return;

			var download = Download;

			if (download is { IsRunning: true }) {
				download.Cancel();
				Invalidate();
				return;
			}

			if (InCache) {
				Main.Instance.RemoveFromCache(Asset.CacheKey());
				Invalidate();
				return;
			}

			Main.Instance.DownloadToCache(new IdentifierCache(_identifier, Asset)).Start().Forget();
			Invalidate();
		}

		#endregion

		#region Description

		private UiNode DescriptionBox()
			=> Ui.Column(
				Ui.Props(
					("style", UiLayout.BOX_STYLE),
					("width", "fill"),
					("height", "auto"),
					("align", "top-left")
				),
				Ui.Text(
					"@localizations/avatar.about.description",
					Ui.Props(
						("style", UiLayout.CAPTION_STYLE),
						("color", "@color/text-strong")
					)
				),
				Ui.Element(
					"text",
					Ui.Props(
						("markdown", Description()),
						("style", UiLayout.BODY_STYLE),
						("width", "fill"),
						("wrap", true)
					),
					(IEnumerable<UiNode>)null
				)
			);

		internal static IDocument Create(IContext context)
      		=> context?.Path == GetStaticKey()
				? new AvatarDocument(context).Build()
				: null;

		#endregion
	}
}
