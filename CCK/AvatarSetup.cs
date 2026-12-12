using System;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nox.Avatars;
using Nox.CCK.Build;
using Nox.CCK.Utils;
using UnityEngine;
using Logger = Nox.CCK.Utils.Logger;

namespace Nox.CCK.Avatars {
	public static class AvatarSetup {
		private static readonly Type[] _incompatibleComponents = {
			typeof(AudioListener),
			typeof(Camera),
			typeof(LightProbeGroup),
			typeof(ReflectionProbe),
			typeof(Terrain),
		};

		public static Func<IAvatarDescriptor, bool> OnCheckRequest;

		public static async UniTask<bool> Prepare(
			IRuntimeAvatar avatar,
			Action<float> progress = null,
			CancellationToken token = default
		) {
			if (avatar == null) {
				Logger.LogError("Avatar descriptor is null.");
				return false;
			}

			progress?.Invoke(0.0f);

			// Vérifier l'annulation dès le début
			if (token.IsCancellationRequested)
				return false;

			var descriptor = avatar.Descriptor;
			var gameObject = descriptor.Anchor;

			if (!gameObject) {
				Logger.LogError("Avatar descriptor root GameObject is null.");
				return false;
			}

			// Disable ApplyRootMotion on the Animator to avoid unwanted movements
			var animator = descriptor.Animator;
			if (!animator) {
				Logger.LogError("Avatar descriptor Animator is null.");
				return false;
			}

			animator.applyRootMotion = false;

			// check is Humanoid and has Avatar
			if (animator.isHuman && animator.avatar) {
				// Ensure the avatar is valid
				if (!animator.avatar.isValid) {
					Logger.LogError("Animator avatar is not valid.");
					return false;
				}

				// Ensure the avatar is properly configured
				if (!animator.avatar.isHuman) {
					Logger.LogError("Animator avatar is not configured as Humanoid.");
					return false;
				}
			}

			descriptor.RefreshModules();

			if (OnCheckRequest == null)
				Logger.LogWarning("No OnCheckRequest is set, the avatar preparation will proceed without external validation.");
			var valid = OnCheckRequest?.Invoke(descriptor) ?? true;

			if (!valid) {
				Logger.LogError("A mod asked to cancel the avatar preparation.");
				return false;
			}

			descriptor.RefreshModules();

			if (token.IsCancellationRequested)
				return false;

			progress?.Invoke(0.1f);

			// Disable incompatible components
			foreach (var type in _incompatibleComponents)
				foreach (var comp in gameObject.GetComponentsInChildren(type, true))
					switch (comp) {
						case Behaviour behaviour:
							behaviour.enabled = false;
							break;
						case Renderer renderer:
							renderer.enabled = false;
							break;
					}

			foreach (var skinned in gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true))
				skinned.updateWhenOffscreen = false;

			var compilable = gameObject
				.GetComponentsInChildren<ICompilable>(true)
				.OrderBy(c => c.CompileOrder)
				.ToArray();

			var compiler = new Compiler(compilable);
			compiler.OnCompilableCompiled.AddListener((e, i, l) => {
				Logger.LogDebug($"Compiled {e.GetType().Name}");
				var compileProgress = 0.2f + 0.5f * (i + 1) / l;
				progress?.Invoke(compileProgress);
			});

			await compiler.Compile(token);

			if (token.IsCancellationRequested)
				return false;

			progress?.Invoke(0.8f);

			var modules = descriptor.Modules;
			Array.Sort(modules, (a, b) => a.Priority.CompareTo(b.Priority));

			// Initialisation des modules en 3 phases : Pre → Init → Post
			var phases = Enum.GetValues(typeof(AvatarModulePhase))
				.Cast<AvatarModulePhase>()
				.ToArray();

			for (var p = 0; p < phases.Length; p++)
				for (var i = 0; i < modules.Length; i++) {
					if (token.IsCancellationRequested)
						return false;

					if (await modules[i].Setup(avatar, phases[p], token)) {
						Logger.LogDebug($"Module {modules[i].GetType().Name}:{phases[p]} initialized successfully.");
					} else {
						Logger.LogError($"Module {modules[i].GetType().Name}:{phases[p]} failed to initialize.");
						return false;
					}

					progress?.Invoke(0.8f + 0.2f * (i + 1 + p * modules.Length) / (phases.Length * modules.Length));

					await UniTask.Yield(cancellationToken: token);
				}

			SetupLayers(avatar, descriptor);

			progress?.Invoke(1.0f);
			return true;
		}

		/// <summary>
		/// Puts the avatar on its own layer, renderers and colliders alike: <c>LocalAvatar</c> for the avatar of the
		/// viewer, <c>RemoteAvatar</c> for the others. Colliders left on <c>Default</c> interact with everything (the
		/// local player ground detects them), and renderers left on <c>Default</c> are drawn by every camera, so a
		/// camera could not leave the local avatar out of its culling mask. The <c>Hand</c> layer belongs to the
		/// physical hands of the player, never to the hands of an avatar.
		/// </summary>
		private static void SetupLayers(IRuntimeAvatar avatar, IAvatarDescriptor descriptor) {
			var anchor = descriptor.Anchor;
			if (!anchor)
				return;

			var local = avatar.Arguments == null
    			|| !avatar.Arguments.TryGetValue("local", out var l)
    			|| l is not false;

			var layerName = local
				? Layers.LocalAvatar
				: Layers.RemoteAvatar;

			if (!Layers.LayerExists(layerName))
				return;

			foreach (var collider in anchor.GetComponentsInChildren<Collider>(true))
				if (collider)
					collider.transform.SetLayer(layerName);

			foreach (var renderer in anchor.GetComponentsInChildren<Renderer>(true))
				if (renderer)
					renderer.transform.SetLayer(layerName);
		}
	}
}
