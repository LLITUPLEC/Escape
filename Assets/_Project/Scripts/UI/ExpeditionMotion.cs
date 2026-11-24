using System.Collections;
using Project.Character;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.UI
{
    /// <summary>One small overlay for transitions; no render textures, post-processing or persistent polling.</summary>
    public sealed class ExpeditionSceneTransition : MonoBehaviour
    {
        private static ExpeditionSceneTransition _instance;
        private CanvasGroup _group;
        private ExpeditionLiftPassage _passage;
        private string _requested;
        private bool _busy;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState() => _instance = null;

        public static void Load(string scene)
        {
            if (string.IsNullOrWhiteSpace(scene) || !Application.CanStreamedLevelBeLoaded(scene)) return;
            if (_instance == null)
            {
                var root = new GameObject("ExpeditionSceneTransition", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup), typeof(GraphicRaycaster));
                DontDestroyOnLoad(root);
                var canvas = root.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 4700;
                var scaler = root.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1080, 1920);
                scaler.matchWidthOrHeight = .5f;
                _instance = root.AddComponent<ExpeditionSceneTransition>();
                _instance._group = root.GetComponent<CanvasGroup>();
                _instance._group.alpha = 0;
                _instance._group.blocksRaycasts = false;
                _instance._passage = ExpeditionLiftPassage.Create((RectTransform)root.transform);
            }
            _instance._requested = scene;
            if (_instance._busy) return;
            _instance.gameObject.SetActive(true);
            _instance.StartCoroutine(_instance.Change());
        }

        private IEnumerator Change()
        {
            _busy = true;
            _group.blocksRaycasts = true;
            try
            {
                var reduced = ExpeditionMotionPreferences.Reduced;
                var started = Time.unscaledTime;
                var painted = _requested;
                var traveller = CharacterAppearance.Body(Resources.Load<Sprite>("Expedition/Art/hero"));
                _passage.SetDestination(painted, traveller);
                var appear = reduced ? .08f : .15f;
                while (Time.unscaledTime - started < appear)
                {
                    var elapsed = Time.unscaledTime - started;
                    _group.alpha = Mathf.SmoothStep(0, 1, elapsed / appear);
                    _passage.Sample(elapsed, reduced);
                    yield return null;
                }
                string loaded;
                do
                {
                    _group.alpha = 1;
                    loaded = _requested;
                    if (painted != loaded)
                    {
                        _passage.SetDestination(loaded, traveller);
                        painted = loaded;
                    }
                    var operation = SceneManager.LoadSceneAsync(loaded);
                    while (operation != null && !operation.isDone)
                    {
                        _passage.Sample(Time.unscaledTime - started, reduced);
                        yield return null;
                    }
                    yield return null; // Scene presentation binds after the destination's Start callbacks.
                    var reveal = Time.unscaledTime;
                    var duration = reduced ? .10f : .25f;
                    while (_requested == loaded && Time.unscaledTime - reveal < duration)
                    {
                        _group.alpha = 1 - Mathf.SmoothStep(0, 1, (Time.unscaledTime - reveal) / duration);
                        _passage.Sample(Time.unscaledTime - started, reduced);
                        yield return null;
                    }
                } while (_requested != loaded); // Recovery or authentication can redirect during a load.
            }
            finally
            {
                _group.alpha = 0;
                _group.blocksRaycasts = false;
                _busy = false;
                gameObject.SetActive(false);
            }
        }
    }

    [DisallowMultipleComponent]
    public sealed class ExpeditionPanelArrival : MonoBehaviour
    {
        private CanvasGroup _group;
        private float _started;
        private bool _running;
        private void OnEnable() => Play();
        public void Play()
        {
            _group = ExpeditionUi.Ensure<CanvasGroup>(gameObject);
            if (ExpeditionMotionPreferences.Reduced) { _group.alpha = 1; _running = false; return; }
            _started = Time.unscaledTime;
            _running = true;
            _group.alpha = 0;
        }
        private void Update()
        {
            if (!_running) return;
            var t = Mathf.Clamp01((Time.unscaledTime - _started) / .17f);
            _group.alpha = Mathf.SmoothStep(0, 1, t);
            _running = t < 1;
        }
        private void OnDisable() { _running = false; if (_group != null) _group.alpha = 1; }
    }
}
