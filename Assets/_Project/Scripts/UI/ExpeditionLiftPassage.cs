using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>The mine hoist passes illuminated landings while the destination scene loads.</summary>
    public sealed class ExpeditionLiftPassage : MonoBehaviour
    {
        private RectTransform _shaft, _carrier, _rope, _safe;
        private TMP_Text _destination;
        private Image _traveller;
        private Image[] _markers;
        private float _direction;

        public static ExpeditionLiftPassage Create(RectTransform parent)
        {
            var root = ExpeditionUi.Fill(parent, "MineLiftPassage", 0, 0, 1, 1, new Color32(10, 23, 26, 255));
            root.raycastTarget = true;
            var view = root.gameObject.AddComponent<ExpeditionLiftPassage>();
            view.Build(root.rectTransform);
            return view;
        }

        private void Build(RectTransform root)
        {
            var world = ExpeditionUi.Fill(root, "ShaftGallery", -.08f, -.08f, 1.08f, 1.08f, Color.white);
            world.sprite = Resources.Load<Sprite>("Expedition/Art/mine-encounter-v2");
            world.enabled = world.sprite != null;
            _shaft = world.rectTransform;
            if (world.sprite != null)
            {
                var fit = world.gameObject.AddComponent<AspectRatioFitter>();
                fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                fit.aspectRatio = world.sprite.rect.width / world.sprite.rect.height;
                _shaft.localScale = Vector3.one * 1.14f;
            }
            ExpeditionUi.Fill(root, "ShaftShade", 0, 0, 1, 1, new Color32(9, 22, 24, 91));
            _rope = ExpeditionUi.Fill(root, "HoistCable", .497f, .55f, .503f, 1, new Color32(45, 39, 32, 255)).rectTransform;
            ExpeditionUi.Fill(_rope, "BraidedEdge", 0, 0, .25f, 1, new Color32(167, 142, 101, 255));

            _carrier = ExpeditionUi.Rect(root, "LiftCar", .5f, .53f, .5f, .53f);
            _traveller = ExpeditionUi.Fill(_carrier, "Explorer", .20f, .10f, .80f, .83f, Color.white);
            _traveller.preserveAspect = true;
            var cage = ExpeditionUi.Fill(_carrier, "IronCage", 0, 0, 1, 1, Color.white);
            cage.sprite = Resources.Load<Sprite>("Expedition/Art/mine-lift-cabin-v3");
            cage.preserveAspect = true;
            _safe = ExpeditionUi.Rect(root, "DestinationSafeArea", 0, 0, 1, 1);
            _safe.gameObject.AddComponent<ExpeditionSafeArea>();
            var plate = ExpeditionUi.Panel(_safe, "StationPlate", .12f, .12f, .88f, .216f);
            plate.pixelsPerUnitMultiplier = 4;
            _destination = ExpeditionUi.Text(plate.transform, "Destination", "", 55,
                .06f, .23f, .94f, .9f, TextAlignmentOptions.Center);
            _destination.fontStyle = FontStyles.Bold;
            _destination.color = new Color32(255, 226, 172, 255);
            _destination.enableAutoSizing = true;
            _destination.fontSizeMin = 30;
            _destination.fontSizeMax = 55;
            _destination.textWrappingMode = TextWrappingModes.NoWrap;
            _markers = new Image[3];
            for (var i = 0; i < _markers.Length; i++)
            {
                var x = .425f + i * .055f;
                _markers[i] = ExpeditionUi.Fill(plate.transform, "SignalLamp", x, .155f, x + .04f, .185f, Color.white);
            }
        }

        public void SetDestination(string scene, Sprite traveller)
        {
            _direction = scene == "MainMenu" ? 1 : -1;
            _destination.text = scene switch
            {
                "MainMenu" => "Убежище", "WorkshopScene" => "Мастерская", "ArenaMenu" => "Арена",
                "MineScene" or "MineScene3D" => "Шахта", "Tutorial" => "Обучение",
                "DuelMatch3" => "Поле боя", _ => "Переход"
            };
            _traveller.sprite = traveller;
            _traveller.enabled = traveller != null;
        }

        public void Sample(float elapsed, bool reduced)
        {
            var size = ((RectTransform)transform).rect.size;
            var height = Mathf.Min(size.y * .43f, size.x * .88f);
            var dimensions = new Vector2(height * (992f / 1586f), height);
            if (_carrier.sizeDelta != dimensions) _carrier.sizeDelta = dimensions;
            var t = reduced ? 0f : elapsed;
            // The cabin eases into view. The opposite drift of the gallery gives it depth.
            var travel = reduced ? 0f : Mathf.Exp(-4.6f * t) * -.085f + .005f * Mathf.Sin(t * 3.3f);
            _carrier.anchoredPosition = new Vector2(0, _direction * size.y * travel);
            _rope.anchorMin = new Vector2(.497f, .53f + (_carrier.anchoredPosition.y + height * .45f) / Mathf.Max(1, size.y));
            if (!reduced) _shaft.localPosition = new Vector3(0, -_direction * size.y * (.019f * Mathf.Sin(t * 1.25f)), 0);
            else _shaft.localPosition = Vector3.zero;
            for (var i = 0; i < _markers.Length; i++)
            {
                var phase = reduced ? .75f : .55f + .45f * Mathf.Cos(t * 4.8f - i * 1.4f);
                _markers[i].color = Color.Lerp(new Color32(106, 77, 49, 255), new Color32(255, 207, 117, 255), phase);
            }
        }
    }
}
