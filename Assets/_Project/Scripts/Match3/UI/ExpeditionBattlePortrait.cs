using Project.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Project.Match3
{
    /// <summary>A head crop for the header; the source Image keeps its full-body sprite for the scene figure.</summary>
    [DisallowMultipleComponent]
    public sealed class ExpeditionBattlePortrait : MonoBehaviour
    {
        private Image _source;
        private Image _pairedPortrait;
        private RawImage _portrait;
        private Sprite _lastSprite;
        private Sprite _fullBodySprite;
        private Sprite _avatarSprite, _avatarBodySprite;
        private float _headCenterX = .5f;
        private bool _localPlayer, _remotePlayer;

        /// <summary>The figure retains the body sprite; its header uses the independently selected avatar.</summary>
        public static void MarkLocalPlayer(Image source)
        {
            if (source == null) return;
            var view = ExpeditionUi.Ensure<ExpeditionBattlePortrait>(source.gameObject);
            view._remotePlayer = false;
            view._localPlayer = true;
            MarkFullBody(source);
            view.Refresh(true);
        }

        // This opt-in comes from the full-body source assignment, never from a
        // square/tall aspect-ratio guess. Unmarked portrait sprites remain intact.
        public static void MarkFullBody(Image source, float headCenterX = .5f)
        {
            if (source == null) return;
            var view = ExpeditionUi.Ensure<ExpeditionBattlePortrait>(source.gameObject);
            if (!view._remotePlayer && view._fullBodySprite == source.sprite &&
                Mathf.Approximately(view._headCenterX, headCenterX)) return;
            if (view._remotePlayer)
            {
                view._remotePlayer = false;
                view._avatarSprite = null;
                view._avatarBodySprite = null;
            }
            view._source = source;
            view._fullBodySprite = source.sprite;
            view._headCenterX = Mathf.Clamp01(headCenterX);
            view.Refresh(true);
        }

        /// <summary>Use a separately authored portrait in the header while preserving the scene figure's body sprite.</summary>
        public static void MarkAvatar(Image source, Sprite avatar)
        {
            if (source == null) return;
            var view = ExpeditionUi.Ensure<ExpeditionBattlePortrait>(source.gameObject);
            if (!view._localPlayer && !view._remotePlayer && view._source == source &&
                view._avatarSprite == avatar && view._avatarBodySprite == source.sprite) return;
            view._source = source;
            view._localPlayer = false;
            view._remotePlayer = false;
            view._avatarSprite = avatar;
            view._avatarBodySprite = source.sprite;
            view.Refresh(true);
        }

        // Both players use the same sprite renderer for commissioned portraits. Its
        // sprite is independent of the full-body Image read by the battle figures.
        public static void MarkRemotePlayer(Image source, Sprite avatar)
        {
            if (source == null) return;
            var view = ExpeditionUi.Ensure<ExpeditionBattlePortrait>(source.gameObject);
            view._localPlayer = false;
            view._remotePlayer = true;
            view._source = source;
            view._avatarSprite = avatar;
            view._fullBodySprite = source.sprite;
            view._headCenterX = .5f;
            view.Refresh(false);
        }

        public void Bind(Image source)
        {
            _source = source;
            if (_portrait == null)
            {
                var existing = transform.Find("ExpeditionHeadCrop");
                _portrait = existing != null ? existing.GetComponent<RawImage>() : null;
                if (_portrait == null)
                    _portrait = ExpeditionUi.Rect(transform, "ExpeditionHeadCrop", 0, 0, 1, 1).gameObject.AddComponent<RawImage>();
                _portrait.rectTransform.localRotation = Quaternion.identity;
                _portrait.rectTransform.localScale = Vector3.one;
                _portrait.raycastTarget = false;
                _portrait.transform.SetAsFirstSibling();
            }
            Refresh(true);
        }

        private void LateUpdate() => Refresh(false);

        private static Sprite PortraitForBody(Sprite body)
        {
            const string suffix = "-body";
            var name = body != null ? body.name : null;
            return name != null && name.EndsWith(suffix, System.StringComparison.Ordinal)
                ? Project.Character.CharacterAppearance.Load(name.Substring(0, name.Length - suffix.Length), true)
                : null;
        }

        private void ShowPairedPortrait(Sprite sprite)
        {
            if (_pairedPortrait == null)
            {
                var rect = ExpeditionUi.Rect(transform, "ExpeditionPairedPortrait", .04f, .04f, .96f, .96f);
                rect.SetSiblingIndex(_portrait.transform.GetSiblingIndex() + 1);
                _pairedPortrait = rect.gameObject.AddComponent<Image>();
                _pairedPortrait.raycastTarget = false;
                _pairedPortrait.preserveAspect = true;
            }
            _pairedPortrait.sprite = sprite;
            _pairedPortrait.enabled = true;
            _portrait.enabled = false;
        }

        private void Refresh(bool force)
        {
            if (_source == null || _portrait == null) return;
            _source.enabled = false;
            var selectedAvatar = _localPlayer ? Project.Character.CharacterAppearance.Avatar()
                : _remotePlayer ? _avatarSprite ?? PortraitForBody(_source.sprite)
                : _source.sprite == _avatarBodySprite ? _avatarSprite : null;
            var sprite = selectedAvatar != null ? selectedAvatar : _source.sprite;
            var usePairedPortrait = selectedAvatar != null && (_localPlayer || _remotePlayer);
            if (!force && sprite == _lastSprite && usePairedPortrait == (_pairedPortrait != null && _pairedPortrait.enabled)) return;
            _lastSprite = sprite;
            if (usePairedPortrait)
            {
                ShowPairedPortrait(sprite);
                return;
            }
            if (_pairedPortrait != null) _pairedPortrait.enabled = false;
            _portrait.enabled = sprite != null;
            if (sprite == null) return;
            var region = sprite.textureRect;
            var crop = new Rect(.04f, .04f, .92f, .92f);
            if (selectedAvatar == null && (_localPlayer || sprite == _fullBodySprite))
            {
                const float height = .28f;
                var width = Mathf.Min(1, height * 1.05f * region.height / region.width);
                crop = new Rect(Mathf.Clamp(_headCenterX - width * .5f, 0, 1 - width), .71f, width, height);
            }
            _portrait.texture = sprite.texture;
            _portrait.uvRect = new Rect((region.x + region.width * crop.x) / sprite.texture.width,
                (region.y + region.height * crop.y) / sprite.texture.height,
                region.width * crop.width / sprite.texture.width, region.height * crop.height / sprite.texture.height);
            _portrait.color = Color.white;
            var fit = ExpeditionUi.Ensure<AspectRatioFitter>(_portrait.gameObject);
            fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fit.aspectRatio = region.width * crop.width / (region.height * crop.height);
        }
    }
}
