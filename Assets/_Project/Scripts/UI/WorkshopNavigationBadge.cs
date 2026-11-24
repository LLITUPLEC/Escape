using System;
using Project.Character;
using Project.Nakama;
using UnityEngine;

namespace Project.UI
{
    [DisallowMultipleComponent]
    public sealed class WorkshopNavigationBadge : MonoBehaviour
    {
        private static (string scope, int[] deadlines) _workshop;
        private ExpeditionGoldCountBadge _badge;
        private int _shownCount = -1;
        private float _nextTick;

        internal static void Remember(CharacterGetRpcResponse profile)
        {
            var scope = profile?.progression?.localAccountScope;
            if (profile?.ok == true && profile.workshop_output_def_ids != null && LocalAccountCacheScope.IsCurrent(scope))
                Remember(scope, ShelterSnapshot.WorkshopDeadlines(profile));
        }

        internal static void Remember(string scope, int[] deadlines)
        {
            _workshop = (scope, deadlines);
        }

        private void OnEnable() => _nextTick = 0;

        private void Update()
        {
            var time = Time.unscaledTime;
            if (time < _nextTick) return;
            _nextTick = time + .5f;
            ShowReadyCount(CountReady(LocalAccountCacheScope.Current, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }

        private static int CountReady(string scope, long now)
        {
            if (scope == null || _workshop.scope != scope || _workshop.deadlines == null) return 0;
            var ready = 0;
            foreach (var end in _workshop.deadlines)
                if (end <= now) ready++;
            return ready;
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
