using System;
using Project.Character;
using Project.Nakama;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    [DisallowMultipleComponent]
    public sealed class WorkshopNavigationBadge : MonoBehaviour
    {
        private static (string scope, int generation, int epoch, int[] deadlines) _workshop;
        private Button _button;
        private Image _anvil, _forgeGlow;
        private Vector3 _restScale;
        private bool _showReadyBadge, _working;
        private ExpeditionGoldCountBadge _badge;
        private int _shownCount = -1;
        private float _nextTick, _nextFrame;

        internal static void Bind(Button button, bool showReadyBadge)
        {
            var view = ExpeditionUi.Ensure<WorkshopNavigationBadge>(button.gameObject);
            view._button = button;
            view._showReadyBadge = showReadyBadge;
            view._anvil = button.transform.Find("Icon")?.GetComponent<Image>();
            if (view._anvil != null && view._forgeGlow == null)
            {
                view._restScale = view._anvil.rectTransform.localScale;
                var glow = ExpeditionUi.Fill(button.transform, "WorkshopForgeGlow", .065f, .25f, .935f, .99f,
                    new Color(1f, .51f, .13f, 1f));
                glow.sprite = ExpeditionDifficultyAura.SharedGlow;
                glow.preserveAspect = true;
                glow.raycastTarget = false;
                glow.transform.SetSiblingIndex(view._anvil.transform.GetSiblingIndex());
                glow.enabled = false;
                view._forgeGlow = glow;
            }
            view.RefreshState(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        internal static void Remember(CharacterGetRpcResponse profile)
        {
            var scope = profile?.progression?.localAccountScope;
            if (profile?.ok == true && profile.workshop_output_def_ids != null)
                Remember(scope, ShelterSnapshot.WorkshopDeadlines(profile));
        }

        internal static void Remember(string scope, int[] deadlines)
        {
            if (!LocalAccountCacheScope.IsCurrent(scope)) return;
            _workshop = (scope, NakamaBootstrap.Instance.AuthenticationGeneration, NakamaBootstrap.GetLocalSessionEpoch(), deadlines);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => _workshop = default;

        private void OnEnable() => _nextTick = 0;
        private void OnDisable() => SetWorking(false);

        private void Update()
        {
            var time = Time.unscaledTime;
            if (time >= _nextTick)
            {
                _nextTick = time + .5f;
                RefreshState(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            if (!_working || time < _nextFrame) return;
            _nextFrame = time + 1f / 24f;
            RenderActivity(time);
        }

        private void RefreshState(long now)
        {
            var scope = LocalAccountCacheScope.Current;
            var ready = 0;
            var crafting = false;
            if (scope != null && _workshop.scope == scope &&
                _workshop.generation == NakamaBootstrap.Instance.AuthenticationGeneration &&
                _workshop.epoch == NakamaBootstrap.GetLocalSessionEpoch() && _workshop.deadlines != null)
            {
                foreach (var end in _workshop.deadlines)
                {
                    if (end <= now) ready++;
                    else crafting = true;
                }
            }
            if (_showReadyBadge) ShowReadyCount(ready);
            SetWorking(crafting && _anvil != null && _anvil.sprite != null && _forgeGlow != null && _button.IsInteractable());
        }

        private void SetWorking(bool working)
        {
            if (_working == working) return;
            _working = working;
            if (_forgeGlow != null) _forgeGlow.enabled = working;
            if (working) RenderActivity(Time.unscaledTime);
            else if (_anvil != null) _anvil.rectTransform.localScale = _restScale;
        }

        private void RenderActivity(float time)
        {
            if (_forgeGlow == null || _anvil == null) return;
            var reduced = ExpeditionMotionPreferences.Reduced;
            var heat = reduced ? .45f : .5f + .5f * Mathf.Sin(time * 4.25f);
            _forgeGlow.canvasRenderer.SetAlpha(.35f + heat * .32f);
            var scale = _restScale * (reduced ? 1 : 1 + heat * .09f);
            if (_anvil.rectTransform.localScale != scale) _anvil.rectTransform.localScale = scale;
        }

        private void ShowReadyCount(int count)
        {
            if (_shownCount == count) return;
            if (_badge == null)
            {
                var layer = ExpeditionUi.Rect(transform, "WorkshopBadgeLayer", 0, 0, 1, 1);
                _badge = ExpeditionGoldCountBadge.Build(layer, "WorkshopReadyBadge", "ReadyCount", new Vector2(-7, -6));
            }
            _shownCount = count;
            _badge.Present(count);
        }
    }
}
