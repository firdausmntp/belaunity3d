using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;
using Vuforia;
using Image = UnityEngine.UI.Image;

public sealed class ArVideoExperience : MonoBehaviour
{
    [SerializeField] private bool videoMode;
    [SerializeField] private Texture2D markerImage;
    [SerializeField] private Shader videoShader;
    [SerializeField, Min(0.01f)] private float markerWidth = 0.18f;

    private static readonly Color PanelColor = new Color32(16, 27, 44, 235);
    private static readonly Color ButtonColor = new Color32(35, 66, 91, 255);
    private static readonly Color AccentColor = new Color32(44, 104, 90, 255);

    private VuforiaApplication application;
    private ImageTargetBehaviour imageTarget;
    private VideoPlayer player;
    private VideoClip clip;
    private Material videoMaterial;
    private MeshRenderer videoSurface;
    private GameObject transportControls;
    private Button playButton;
    private Button pauseButton;
    private Button stopButton;
    private RectTransform safeArea;
    private Rect lastSafeArea;
    private Vector2Int lastScreenSize;
    private Font font;
    private Text statusText;
    private bool markerTracked;
    private bool playRequested;
    private bool preparing;
    private bool showVideo;
    private bool changingScene;

    private void Start()
    {
        CreateInterface();
        if (!videoMode)
            return;

        clip = Resources.Load<VideoClip>("VideoBangunan");
        if (markerImage == null || !markerImage.isReadable || clip == null || videoShader == null)
        {
            SetStatus("Aset Video AR belum siap.");
            Debug.LogError("Video AR needs a readable marker, the VideoBangunan clip, and the URP Unlit shader.", this);
            return;
        }

        application = VuforiaApplication.Instance;
        application.OnVuforiaStarted += RegisterMarker;
        if (application.IsRunning)
            RegisterMarker();
    }

    private void Update()
    {
        var screenSize = new Vector2Int(Screen.width, Screen.height);
        var area = Screen.safeArea;
        if (safeArea == null || screenSize.x == 0 || screenSize.y == 0 ||
            (screenSize == lastScreenSize && area == lastSafeArea))
            return;

        lastScreenSize = screenSize;
        lastSafeArea = area;
        safeArea.anchorMin = new Vector2(area.xMin / screenSize.x, area.yMin / screenSize.y);
        safeArea.anchorMax = new Vector2(area.xMax / screenSize.x, area.yMax / screenSize.y);
    }

    private void RegisterMarker()
    {
        if (imageTarget != null)
            return;

        try
        {
            imageTarget = VuforiaBehaviour.Instance.ObserverFactory.CreateImageTarget(markerImage, markerWidth, "MarkerBangunan");
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
        }

        if (imageTarget == null)
        {
            SetStatus("Marker gagal dimuat.");
            return;
        }

        var screen = GameObject.CreatePrimitive(PrimitiveType.Plane);
        screen.name = "Layar Video";
        screen.transform.SetParent(imageTarget.transform, false);
        screen.transform.localPosition = Vector3.up * 0.001f;
        screen.transform.localRotation = Quaternion.AngleAxis(180f, Vector3.up);
        float videoAspect = (float)clip.width / clip.height;
        float markerAspect = (float)markerImage.width / markerImage.height;
        float videoWidth = Mathf.Min(markerWidth, markerWidth / markerAspect * videoAspect);
        screen.transform.localScale = new Vector3(videoWidth / 10f, 1f, videoWidth / videoAspect / 10f);
        screen.GetComponent<Collider>().enabled = false;

        videoMaterial = new Material(videoShader);
        videoSurface = screen.GetComponent<MeshRenderer>();
        videoSurface.sharedMaterial = videoMaterial;
        videoSurface.shadowCastingMode = ShadowCastingMode.Off;
        videoSurface.receiveShadows = false;
        videoSurface.enabled = false;

        player = screen.AddComponent<VideoPlayer>();
        player.playOnAwake = false;
        player.source = VideoSource.VideoClip;
        player.clip = clip;
        player.isLooping = true;
        player.renderMode = VideoRenderMode.MaterialOverride;
        player.targetMaterialRenderer = videoSurface;
        player.targetMaterialProperty = "_BaseMap";
        player.audioOutputMode = VideoAudioOutputMode.Direct;
        player.prepareCompleted += OnVideoPrepared;
        player.errorReceived += OnVideoError;
        imageTarget.OnTargetStatusChanged += OnMarkerStatusChanged;
        SetStatus("Arahkan kamera ke kartu marker.");
        OnMarkerStatusChanged(imageTarget, imageTarget.TargetStatus);
    }

    private void OnMarkerStatusChanged(ObserverBehaviour observer, TargetStatus status)
    {
        bool tracked = status.Status == Status.TRACKED;
        if (tracked == markerTracked)
            return;

        markerTracked = tracked;
        transportControls.SetActive(tracked);
        videoSurface.enabled = tracked && showVideo;
        if (!tracked)
        {
            if (player.isPlaying)
                player.Pause();
            SetStatus("Arahkan kamera ke kartu marker.");
            return;
        }

        if (playRequested)
            PlayVideo();
        else
            SetStatus(showVideo ? "Video dijeda." : "Marker terdeteksi. Tekan Putar.");
    }

    private void PlayVideo()
    {
        if (!markerTracked)
            return;

        playRequested = true;
        if (player.isPrepared)
        {
            OnVideoPrepared(player);
            return;
        }

        SetStatus("Menyiapkan video…");
        if (preparing)
            return;

        preparing = true;
        player.Prepare();
    }

    private void OnVideoPrepared(VideoPlayer preparedPlayer)
    {
        preparing = false;
        if (!markerTracked || !playRequested)
            return;

        preparedPlayer.Play();
        showVideo = true;
        videoSurface.enabled = true;
        SetStatus("Video sedang diputar.");
    }

    private void PauseVideo()
    {
        playRequested = false;
        if (player.isPlaying)
            player.Pause();
        SetStatus("Video dijeda.");
    }

    private void StopVideo()
    {
        playRequested = false;
        preparing = false;
        showVideo = false;
        player.Stop();
        videoSurface.enabled = false;
        SetStatus("Marker terdeteksi. Tekan Putar.");
    }

    private void OnVideoError(VideoPlayer source, string message)
    {
        playRequested = false;
        preparing = false;
        showVideo = false;
        videoSurface.enabled = false;
        SetStatus("Video gagal diputar. Coba tekan Putar lagi.");
        Debug.LogWarning(message, this);
    }

    private void CreateInterface()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

        var canvasObject = new GameObject("Kontrol AR", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 20;
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(720, 1280);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        safeArea = new GameObject("Area aman", typeof(RectTransform)).GetComponent<RectTransform>();
        safeArea.SetParent(canvasObject.transform, false);
        safeArea.anchorMin = Vector2.zero;
        safeArea.anchorMax = Vector2.one;
        safeArea.offsetMin = Vector2.zero;
        safeArea.offsetMax = Vector2.zero;

        if (!videoMode)
        {
            AddButton(safeArea, "Video AR", Vector2.one, new Vector2(-118, -56), new Vector2(194, 68), AccentColor,
                () => ChangeScene("VideoAR"));
            return;
        }

        AddButton(safeArea, "Kembali", new Vector2(0, 1), new Vector2(110, -56), new Vector2(176, 68), ButtonColor,
            () => ChangeScene("Markerless"));

        var panel = new GameObject("Panel pemutaran", typeof(RectTransform), typeof(Image));
        var panelRect = panel.GetComponent<RectTransform>();
        panelRect.SetParent(safeArea, false);
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.right;
        panelRect.offsetMin = new Vector2(22, 22);
        panelRect.offsetMax = new Vector2(-22, 168);
        var panelImage = panel.GetComponent<Image>();
        panelImage.color = PanelColor;
        panelImage.raycastTarget = false;

        statusText = AddLabel(panelRect, "Menyiapkan kamera…", 27, FontStyle.Normal);
        statusText.rectTransform.anchorMin = new Vector2(0, 0.52f);
        statusText.rectTransform.offsetMin = new Vector2(18, 0);
        statusText.rectTransform.offsetMax = new Vector2(-18, 0);

        transportControls = new GameObject("Putar, Jeda, Berhenti", typeof(RectTransform));
        var transport = transportControls.GetComponent<RectTransform>();
        transport.SetParent(panelRect, false);
        transport.anchorMin = new Vector2(0.5f, 0);
        transport.anchorMax = transport.anchorMin;
        transport.anchoredPosition = new Vector2(0, 44);
        transport.sizeDelta = Vector2.zero;
        var size = new Vector2(150, 62);
        playButton = AddButton(transport, "Putar", new Vector2(0.5f, 0.5f), new Vector2(-160, 0), size, AccentColor, PlayVideo);
        pauseButton = AddButton(transport, "Jeda", new Vector2(0.5f, 0.5f), Vector2.zero, size, ButtonColor, PauseVideo);
        stopButton = AddButton(transport, "Berhenti", new Vector2(0.5f, 0.5f), new Vector2(160, 0), size, ButtonColor, StopVideo);
        transportControls.SetActive(false);
    }

    private Button AddButton(RectTransform parent, string caption, Vector2 anchor, Vector2 position, Vector2 size,
        Color color, UnityAction action)
    {
        var buttonObject = new GameObject(caption, typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = buttonObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        var image = buttonObject.GetComponent<Image>();
        image.color = color;
        var button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(action);
        AddLabel(rect, caption, 27, FontStyle.Bold);
        return button;
    }

    private Text AddLabel(RectTransform parent, string caption, int size, FontStyle style)
    {
        var label = new GameObject("Teks", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
        label.rectTransform.SetParent(parent, false);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
        label.text = caption;
        label.font = font;
        label.fontSize = size;
        label.fontStyle = style;
        label.alignment = TextAnchor.MiddleCenter;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 16;
        label.resizeTextMaxSize = size;
        label.color = Color.white;
        label.raycastTarget = false;
        return label;
    }

    private void SetStatus(string message)
    {
        statusText.text = message;
        playButton.interactable = markerTracked && !playRequested;
        pauseButton.interactable = markerTracked && showVideo && playRequested;
        stopButton.interactable = markerTracked && (showVideo || playRequested);
    }

    private void ChangeScene(string sceneName)
    {
        if (changingScene)
            return;

        changingScene = true;
        SceneManager.LoadSceneAsync(sceneName);
    }

    private void OnDestroy()
    {
        if (application != null)
            application.OnVuforiaStarted -= RegisterMarker;
        if (imageTarget != null)
            imageTarget.OnTargetStatusChanged -= OnMarkerStatusChanged;
        if (videoMaterial != null)
            Destroy(videoMaterial);
    }
}
