using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Match3
{
    public sealed partial class DuelMatch3Manager
    {
        private M3ArenaMeadReward _arenaMeadReward;
        private string _arenaMeadOutcomeMatchId;
        private Coroutine _arenaMeadAnimation;
        private readonly List<ArenaMeadStamp> _arenaMeadStamps = new();

        private sealed class ArenaMeadStamp
        {
            public RectTransform Row;
            public TMP_Text Value, Bonus;
            public Vector3 Alongside, Target;
            public int Before, Added, Displayed;
        }

        private void ApplyArenaGameOverRewards(M3GameOverMsg result)
        {
            _arenaGameOverRound = result.arenaRound ?? string.Empty;
            _arenaGameOverBetTier = result.arenaBetTier ?? string.Empty;
            _arenaGameOverKind = result.arenaKind ?? string.Empty;
            _arenaMeadReward = null;
            _arenaMeadOutcomeMatchId = null;
            if (_isArenaTournamentMatch && _pendingGameOverWon && _arenaGameOverRound == "final")
            {
                ClearLastPveRewards();
                _lastRewardGold = Mathf.Max(0, result.rewardGold);
                _lastRewardOre = Mathf.Max(0, result.rewardOre);
                _arenaMeadReward = result.arenaMeadReward;
                _lastRewardText = BuildRewardLinesTextFull(0, _lastRewardGold, _lastRewardOre, 0, 0, "", 0, "", "", 0);
            }
            ApplyOwnArenaCraftRewards(result);
        }

        private bool TryRestoreArenaMeadOutcome(Match3RecoveryReply recovery)
        {
            if (!Match3RecoveryService.CanPresentArenaMeadOutcome(recovery, _battleOwnerScope, _battleAuthenticationGeneration))
                return false;

            var result = recovery.arena_result;
            Match3LaunchContext.ClearRecoveredMatch();
            Match3RecoveryService.RememberTerminal(recovery.match_id);
            StopMatchReveal();
            _matchRevealPending = false;
            _searchingPanel?.Hide();
            _isArenaTournamentMatch = true;
            _pendingGameOver = _pendingGameOverWon = true;
            _pendingGameOverDraw = _matchCancelled = false;
            ApplyArenaGameOverRewards(result);
            _arenaMeadOutcomeMatchId = recovery.match_id;
            TryShowDeferredGameOver();
            return true;
        }

        private void PrepareArenaMeadRewardRow(RectTransform row, TMP_Text value, int before, int bonus)
        {
            var go = new GameObject("MeadBonus", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.transform.SetParent(row, false);
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var label = go.GetComponent<TextMeshProUGUI>();
            label.font = value.font;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = label.fontSizeMax = value.fontSize * .95f;
            label.fontSizeMin = 22;
            label.enableAutoSizing = true;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.color = new Color32(184, 253, 81, 255);
            label.alpha = 0;
            label.raycastTarget = false;
            label.text = "+" + bonus;
            _arenaMeadStamps.Add(new ArenaMeadStamp { Row = row, Value = value, Bonus = label, Before = before, Added = bonus });
        }

        private void StartArenaMeadRewardsAnimation()
        {
            if (_arenaMeadStamps.Count > 0) _arenaMeadAnimation = StartCoroutine(AnimateArenaMeadRewards());
        }

        private void ClearArenaMeadRewardsAnimation()
        {
            if (_arenaMeadAnimation != null) StopCoroutine(_arenaMeadAnimation);
            _arenaMeadAnimation = null;
            _arenaMeadStamps.Clear();
        }

        private IEnumerator AnimateArenaMeadRewards()
        {
            const float delay = .28f, fall = .55f, impact = .16f, hold = .70f, fly = .68f, count = .56f, stagger = .14f;
            const float end = fall + hold + fly + count;
            yield return null;
            Canvas.ForceUpdateCanvases();
            foreach (var stamp in _arenaMeadStamps)
            {
                stamp.Value.ForceMeshUpdate();
                var valueBounds = stamp.Value.textBounds;
                var rowBounds = stamp.Row.rect;
                stamp.Target = stamp.Row.InverseTransformPoint(stamp.Value.transform.TransformPoint(valueBounds.center));
                var valueRight = stamp.Row.InverseTransformPoint(stamp.Value.transform.TransformPoint(valueBounds.max));
                var bonusWidth = Mathf.Clamp(stamp.Bonus.preferredWidth + 16f, 84f, rowBounds.width * .36f);
                stamp.Bonus.rectTransform.sizeDelta = new Vector2(bonusWidth, 70f);
                stamp.Alongside = new Vector3(Mathf.Min(valueRight.x + 12f + bonusWidth / 2f,
                    rowBounds.xMax - bonusWidth / 2f - 18f), stamp.Target.y + 7f);
            }

            // A slow first frame must not skip the stamp when opening the outcome on mobile.
            for (float elapsed = 0; elapsed < delay + end + stagger * (_arenaMeadStamps.Count - 1);
                 elapsed += Mathf.Min(Time.unscaledDeltaTime, .08f))
            {
                for (var i = 0; i < _arenaMeadStamps.Count; i++)
                {
                    var stamp = _arenaMeadStamps[i];
                    var t = elapsed - delay - i * stagger;
                    var rt = stamp.Bonus.rectTransform;
                    if (t < 0) continue;
                    if (t < fall)
                    {
                        var p = t / fall;
                        var drop = p * p;
                        rt.localPosition = stamp.Alongside + Vector3.up * Mathf.Lerp(94f, 0f, drop);
                        rt.localScale = Vector3.one * Mathf.Lerp(1.60f, 1f, drop);
                        rt.localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(34f, 18f, drop));
                        stamp.Bonus.alpha = Mathf.SmoothStep(0f, 1f, p / .70f);
                    }
                    else
                    {
                        var flight = Mathf.Clamp01((t - fall - hold) / fly);
                        var travel = flight * flight;
                        var press = Mathf.Clamp01((t - fall) / impact);
                        rt.localPosition = Vector3.Lerp(stamp.Alongside, stamp.Target, travel)
                            + Vector3.up * (17f * Mathf.Sin(Mathf.PI * travel));
                        rt.localScale = Vector3.one * (Mathf.Lerp(1f, .35f, travel) - .14f * Mathf.Sin(Mathf.PI * press));
                        rt.localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(18f, 0f, travel));
                        stamp.Bonus.alpha = 1f - Mathf.InverseLerp(.37f, 1f, flight);

                        var combine = Mathf.Clamp01((t - fall - hold - fly) / count);
                        var current = Mathf.RoundToInt(Mathf.Lerp(0f, stamp.Added, combine));
                        if (current != stamp.Displayed)
                        {
                            stamp.Displayed = current;
                            stamp.Value.text = "+" + (stamp.Before + current);
                        }
                    }
                }
                yield return null;
            }

            foreach (var stamp in _arenaMeadStamps)
            {
                stamp.Value.text = "+" + (stamp.Before + stamp.Added);
                stamp.Bonus.gameObject.SetActive(false);
            }
            _arenaMeadAnimation = null;
        }
    }
}
