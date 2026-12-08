using System;
using Nox.Avatars.Controllers;
using Cysharp.Threading.Tasks;
using Nox.Avatars.Runtime.client;
using Nox.CCK.Convertors;
using Nox.CCK.Language;
using Nox.CCK.Network.Assets;
using Nox.CCK.Utils;
using Nox.UI.Declarative;
using Nox.UI.Declarative.Layouts;
using Nox.UI.Widgets;
using UnityEngine;

namespace Nox.Avatars.Runtime.widget {
	public class AvatarWidget : IWidgetDocument {
		public static string GetDefaultPath()
			=> "avatar";

		public static IWidgetGenerator Generator()
			=> new WidgetGenerator(context => GetCurrentAvatarIdentifier().IsValid() ? new AvatarWidget(context) : null);

		private readonly IContext _context;

		private UiNode _root;
		private bool   _loaded;
		private string _title;
		private string _banner;

		public AvatarWidget(IContext context)
			=> _context = context;

		public string Path
			=> GetDefaultPath();

		public Vector2Int Size
			=> new(3, 2);

		public int Priority
			=> 98;

		public INode Root {
			get {
				if (_root != null && !_root.IsDirty)
					return _root;

				_root = Build();
				Load();

				return _root;
			}
		}

		static internal Identifier GetCurrentAvatarIdentifier() {
			var controller = Main.Instance.ControllerAPI?.Current;
			if (controller is not IControllerAvatar ca) return Identifier.Invalid;
			var avatar = ca.GetAvatar();
			return avatar?.Identifier ?? Identifier.Invalid;
		}

		private UiNode Build()
			=> UiWidgetCard.Tile(
				UiWidgetCard.Cover(_banner),
				string.IsNullOrEmpty(_title)
					? new Language("avatar.no_avatar")
					: Language.Literal(_title),
				OnClick,
				icon: "icons/avatar.png"
			);

		private void Load() {
			if (_loaded)
				return;

			_loaded = true;
			Fetch().Forget();
		}

		private async UniTask Fetch() {
			var identifier = GetCurrentAvatarIdentifier();

			if (!identifier.IsValid())
				return;

			var avatar = await Main.Instance.Network.Fetch(identifier);

			if (avatar == null)
				return;

			_title  = avatar.Title?.Resolve() ?? identifier.ToString();
			_banner = avatar.BestImage(16f / 9f)?.Url;

			if (_root != null)
				_root.IsDirty = true;
		}

		private void OnClick()
			=> _context?.Tab?.Navigate(AvatarPage.GetStaticKey(), ("identifier", GetCurrentAvatarIdentifier()));
	}
}
