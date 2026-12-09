using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;
using Vuforia;
using Image = UnityEngine.UI.Image;

public sealed class MarkerlessPlacement : MonoBehaviour
{
    public const float DragThresholdPixels = 16f;
    public const float FullScreenRotationDegrees = 270f;
    public const float AutoRotateDegreesPerSecond = 22f;
    public const float MinScaleFactor = 0.4f;
    public const float MaxScaleFactor = 2.5f;
    private const float MouseWheelZoomStep = 0.08f;

    private static readonly Color PanelColor = new Color32(16, 27, 44, 225);
    private static readonly Color ButtonColor = new Color32(35, 66, 91, 255);
    private static readonly Color AccentColor = new Color32(44, 104, 90, 255);

    [SerializeField] private PlaneFinderBehaviour planeFinder;
    [SerializeField] private ContentPositioningBehaviour positioning;
    [SerializeField] private Text info;

    private readonly List<RaycastResult> uiHits = new List<RaycastResult>();
    private readonly HashSet<int> ignoredTouchIds = new HashSet<int>();
    private readonly List<int> staleTouchIds = new List<int>();

    private VuforiaApplication vuforiaApp;
    private DevicePoseBehaviour devicePose;
    private HitTestResult lastAutomaticHit;
    private string description;
    private float lastHitTime;
    private bool hasDetectedSurface;
    private bool receivedHit;
    private bool placed;
    private bool fallbackMode;
    private bool vuforiaInitialized;

    private Transform modelRoot;
    private Vector3 baseLocalPosition;
    private Quaternion baseLocalRotation = Quaternion.identity;
    private Vector3 baseLocalScale = Vector3.one;
    private float yawOffsetDegrees;
    private float scaleFactor = 1f;
    private bool autoRotateEnabled = true;

    private bool ignoreTouchesUntilAllReleased;
    private bool trackingSingleTouch;
    private int activeTouchId = -1;
    private Vector2 pressStartPos;
    private Vector2 lastSinglePos;
    private bool isDragging;
    private bool wasPinching;
    private bool hadPinchThisGesture;
    private float previousPinchDistance;
    private bool isInteracting;
    private bool mouseBlockedByUi;

    private GameObject overlayCanvasObject;
    private RectTransform safeArea;
    private GameObject controlsRoot;
    private Image autoRotateButtonImage;
    private Text autoRotateButtonLabel;
    private Text gestureHintLabel;
    private Rect lastSafeArea;
    private Vector2Int lastScreenSize;
    private Font uiFont;

    public static float NormalizeYaw(float degrees)
    {
        if (!float.IsFinite(degrees))
            return 0f;

        float wrapped = degrees % 360f;
        return wrapped < 0f ? wrapped + 360f : wrapped;
    }

    public static float ComputeDragYaw(float currentYaw, float deltaX, float screenWidth,
        float degreesPerScreenWidth = FullScreenRotationDegrees)
    {
        if (!float.IsFinite(deltaX) || !float.IsFinite(screenWidth) || screenWidth <= 0f)
            return NormalizeYaw(currentYaw);

        float effectiveWidth = Mathf.Max(screenWidth, 320f);
        return NormalizeYaw(currentYaw - deltaX * (degreesPerScreenWidth / effectiveWidth));
    }

    public static float ComputeAutoRotateYaw(float currentYaw, float deltaTime,
        float degreesPerSecond = AutoRotateDegreesPerSecond)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0f || !float.IsFinite(degreesPerSecond))
            return NormalizeYaw(currentYaw);

        return NormalizeYaw(currentYaw + degreesPerSecond * deltaTime);
    }

    public static float ComputeClampedScale(float currentScale, float ratio,
        float minScale = MinScaleFactor, float maxScale = MaxScaleFactor)
    {
        float safeCurrent = float.IsFinite(currentScale) && currentScale > 0f ? currentScale : 1f;
        if (!float.IsFinite(ratio) || ratio <= 0f)
            return Mathf.Clamp(safeCurrent, minScale, maxScale);

        return Mathf.Clamp(safeCurrent * ratio, minScale, maxScale);
    }

    public static Vector3 ComputeScaledLocalPosition(Vector3 baseLocalPos, float currentScaleFactor)
    {
        float safeScale = float.IsFinite(currentScaleFactor) && currentScaleFactor > 0f ? currentScaleFactor : 1f;
        return baseLocalPos * safeScale;
    }

    private void Awake()
    {
        if (info != null)
        {
            description = info.text;
            SetInfo("Menyiapkan sensor AR…");
        }

        CreateInteractionUi();
    }

    private void OnEnable()
    {
        if (planeFinder != null)
        {
            planeFinder.OnAutomaticHitTest.AddListener(ShowPlacementPrompt);
            planeFinder.OnInteractiveHitTest.AddListener(RecordHit);
        }

        if (positioning != null)
            positioning.OnContentPlaced.AddListener(ShowDescription);

        vuforiaApp = VuforiaApplication.Instance;
        if (vuforiaApp != null)
        {
            vuforiaApp.OnVuforiaStarted += InitializeVuforia;
            if (vuforiaApp.IsRunning)
                InitializeVuforia();
        }
    }

    private void OnDisable()
    {
        if (planeFinder != null)
        {
            planeFinder.OnAutomaticHitTest.RemoveListener(ShowPlacementPrompt);
            planeFinder.OnInteractiveHitTest.RemoveListener(RecordHit);
        }

        if (positioning != null)
            positioning.OnContentPlaced.RemoveListener(ShowDescription);

        if (vuforiaApp != null)
            vuforiaApp.OnVuforiaStarted -= InitializeVuforia;

        if (devicePose != null)
        {
            devicePose.OnTargetStatusChanged -= OnDevicePoseStatusChanged;
            devicePose = null;
        }

        ResetGestureState();
        vuforiaInitialized = false;
    }

    private void OnDestroy()
    {
        if (overlayCanvasObject != null)
            Destroy(overlayCanvasObject);
    }

    private void InitializeVuforia()
    {
        if (vuforiaInitialized)
            return;

        var behaviour = VuforiaBehaviour.Instance;
        if (behaviour == null || behaviour.World == null)
        {
            SetInfo("Menunggu kamera Vuforia siap…");
            return;
        }

        vuforiaInitialized = true;

        if (!behaviour.World.AnchorsSupported)
        {
            fallbackMode = true;
            var provider = VuforiaRuntimeUtilities.GetActiveFusionProvider();
            SetInfo($"ARCore tidak aktif ({provider}). Sentuh layar untuk menempatkan model.");
            return;
        }

        fallbackMode = false;
        devicePose = behaviour.DevicePoseBehaviour;
        if (devicePose != null)
        {
            if (!devicePose.enabled)
                devicePose.enabled = true;
            devicePose.OnTargetStatusChanged += OnDevicePoseStatusChanged;
            UpdateTrackingPrompt(devicePose.TargetStatus);
        }
        else
        {
            SetInfo("Gerakkan kamera perlahan ke lantai atau meja bertekstur.");
        }
    }

    private void OnDevicePoseStatusChanged(ObserverBehaviour observer, TargetStatus status)
    {
        if (!placed && !hasDetectedSurface)
            UpdateTrackingPrompt(status);
    }

    private void UpdateTrackingPrompt(TargetStatus status)
    {
        if (placed || fallbackMode)
            return;

        if (status.Status == Status.TRACKED || status.Status == Status.EXTENDED_TRACKED)
        {
            SetInfo("Arahkan kamera ke lantai atau meja datar yang bertekstur.");
            return;
        }

        switch (status.StatusInfo)
        {
            case StatusInfo.INITIALIZING:
                SetInfo("Menyiapkan sensor AR. Gerakkan kamera perlahan.");
                break;
            case StatusInfo.EXCESSIVE_MOTION:
                SetInfo("Gerakkan kamera lebih pelan.");
                break;
            case StatusInfo.INSUFFICIENT_LIGHT:
                SetInfo("Cahaya terlalu redup. Pindah ke area lebih terang.");
                break;
            case StatusInfo.INSUFFICIENT_FEATURES:
                SetInfo("Permukaan terlalu polos/mengkilap. Arahkan ke bidang bertekstur.");
                break;
            default:
                SetInfo("Mencari permukaan datar. Gerakkan kamera perlahan.");
                break;
        }
    }

    private void Update()
    {
        UpdateSafeArea();

        if (!fallbackMode && !placed && hasDetectedSurface && Time.unscaledTime - lastHitTime > 0.8f)
        {
            hasDetectedSurface = false;
            if (devicePose != null)
                UpdateTrackingPrompt(devicePose.TargetStatus);
        }

        if (!placed)
        {
            if (!TryGetInitialTapPosition(out var tapPosition))
                return;

            if (IsPointerOverControl(tapPosition))
                return;

            TryPlaceOrReposition();
            return;
        }

        ProcessPlacedGestures();

        if (autoRotateEnabled && !isInteracting && modelRoot != null)
        {
            yawOffsetDegrees = ComputeAutoRotateYaw(yawOffsetDegrees, Time.deltaTime);
            ApplyModelTransform();
        }
    }

    private void TryPlaceOrReposition()
    {
        if (fallbackMode)
        {
            PlaceInFallbackMode();
            return;
        }

        if (planeFinder == null || positioning == null)
            return;

        receivedHit = false;
        planeFinder.PerformHitTest(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));

        if (!receivedHit && lastAutomaticHit != null && Time.unscaledTime - lastHitTime <= 0.8f)
            positioning.PositionContentAtPlaneAnchor(lastAutomaticHit);

        if (!placed)
        {
            SetInfo(receivedHit
                ? "Tahan HP stabil, lalu sentuh layar lagi untuk menempatkan model."
                : "Permukaan belum terdeteksi. Gerakkan kamera perlahan ke lantai/meja bertekstur.");
        }
    }

    private void ProcessPlacedGestures()
    {
        var touchscreen = Touchscreen.current;
        if (touchscreen != null)
        {
            ProcessTouchGestures(touchscreen);
            return;
        }

        var mouse = Mouse.current;
        if (mouse != null)
            ProcessMouseGestures(mouse);
    }

    private void ProcessTouchGestures(Touchscreen touchscreen)
    {
        var touches = touchscreen.touches;
        int totalPressed = 0;
        for (int i = 0; i < touches.Count; i++)
        {
            var touch = touches[i];
            if (!touch.press.isPressed)
                continue;

            totalPressed++;
            int touchId = touch.touchId.ReadValue();
            if (touch.press.wasPressedThisFrame && IsPointerOverControl(touch.position.ReadValue()))
                ignoredTouchIds.Add(touchId);
        }

        PruneReleasedIgnoredTouches(touches);

        if (ignoreTouchesUntilAllReleased)
        {
            isInteracting = false;
            if (totalPressed == 0)
                ignoreTouchesUntilAllReleased = false;
            return;
        }

        TouchControl first = null;
        TouchControl second = null;
        int activeCount = 0;

        for (int i = 0; i < touches.Count; i++)
        {
            var touch = touches[i];
            if (!touch.press.isPressed)
                continue;

            int touchId = touch.touchId.ReadValue();
            if (ignoredTouchIds.Contains(touchId))
                continue;

            if (activeCount == 0)
                first = touch;
            else if (activeCount == 1)
                second = touch;

            activeCount++;
            if (activeCount >= 2)
                break;
        }

        if (activeCount >= 2 && first != null && second != null)
        {
            isInteracting = true;
            hadPinchThisGesture = true;
            isDragging = true;
            trackingSingleTouch = false;

            float currentDistance = Vector2.Distance(first.position.ReadValue(), second.position.ReadValue());
            if (wasPinching && previousPinchDistance > 1f && currentDistance > 1f)
                ApplyScaleRatio(currentDistance / previousPinchDistance);

            previousPinchDistance = currentDistance;
            wasPinching = true;
            return;
        }

        if (activeCount == 1 && first != null)
        {
            isInteracting = true;
            Vector2 position = first.position.ReadValue();
            int id = first.touchId.ReadValue();

            if (wasPinching)
            {
                wasPinching = false;
                trackingSingleTouch = true;
                activeTouchId = id;
                lastSinglePos = position;
                return;
            }

            if (!trackingSingleTouch || activeTouchId != id)
            {
                trackingSingleTouch = true;
                activeTouchId = id;
                pressStartPos = position;
                lastSinglePos = position;
                isDragging = false;
                hadPinchThisGesture = false;
                return;
            }

            Vector2 delta = position - lastSinglePos;
            lastSinglePos = position;

            if (!isDragging && Vector2.Distance(position, pressStartPos) >= DragThresholdPixels)
                isDragging = true;

            if (isDragging && !hadPinchThisGesture)
                RotateByDrag(delta.x);

            return;
        }

        if (trackingSingleTouch && !isDragging && !hadPinchThisGesture && !IsPointerOverControl(pressStartPos))
            TryPlaceOrReposition();

        ResetGestureState();
    }

    private void PruneReleasedIgnoredTouches(UnityEngine.InputSystem.Utilities.ReadOnlyArray<TouchControl> touches)
    {
        if (ignoredTouchIds.Count == 0)
            return;

        staleTouchIds.Clear();
        foreach (int id in ignoredTouchIds)
        {
            bool stillPressed = false;
            for (int i = 0; i < touches.Count; i++)
            {
                if (touches[i].press.isPressed && touches[i].touchId.ReadValue() == id)
                {
                    stillPressed = true;
                    break;
                }
            }

            if (!stillPressed)
                staleTouchIds.Add(id);
        }

        for (int i = 0; i < staleTouchIds.Count; i++)
            ignoredTouchIds.Remove(staleTouchIds[i]);
    }

    private void ProcessMouseGestures(Mouse mouse)
    {
        float scrollY = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scrollY) > 0.01f && !IsPointerOverControl(mouse.position.ReadValue()))
        {
            float ratio = scrollY > 0f ? 1f + MouseWheelZoomStep : 1f / (1f + MouseWheelZoomStep);
            ApplyScaleRatio(ratio);
        }

        if (ignoreTouchesUntilAllReleased)
        {
            isInteracting = false;
            if (!mouse.leftButton.isPressed)
                ignoreTouchesUntilAllReleased = false;
            return;
        }

        if (mouse.leftButton.wasPressedThisFrame)
        {
            Vector2 pos = mouse.position.ReadValue();
            mouseBlockedByUi = IsPointerOverControl(pos);
            if (!mouseBlockedByUi)
            {
                trackingSingleTouch = true;
                pressStartPos = pos;
                lastSinglePos = pos;
                isDragging = false;
                hadPinchThisGesture = false;
                isInteracting = true;
            }

            return;
        }

        if (mouse.leftButton.isPressed && !mouseBlockedByUi && trackingSingleTouch)
        {
            isInteracting = true;
            Vector2 pos = mouse.position.ReadValue();
            Vector2 delta = pos - lastSinglePos;
            lastSinglePos = pos;

            if (!isDragging && Vector2.Distance(pos, pressStartPos) >= DragThresholdPixels)
                isDragging = true;

            if (isDragging)
                RotateByDrag(delta.x);

            return;
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            if (!mouseBlockedByUi && trackingSingleTouch && !isDragging)
                TryPlaceOrReposition();

            mouseBlockedByUi = false;
            ResetGestureState();
        }
    }

    private void ResetGestureState()
    {
        trackingSingleTouch = false;
        activeTouchId = -1;
        isDragging = false;
        wasPinching = false;
        hadPinchThisGesture = false;
        previousPinchDistance = 0f;
        isInteracting = false;
    }

    private void RotateByDrag(float deltaX)
    {
        if (modelRoot == null)
            return;

        yawOffsetDegrees = ComputeDragYaw(yawOffsetDegrees, deltaX, Screen.width);
        ApplyModelTransform();
    }

    private void ApplyScaleRatio(float ratio)
    {
        if (modelRoot == null)
            return;

        scaleFactor = ComputeClampedScale(scaleFactor, ratio);
        ApplyModelTransform();
        UpdateGestureHintLabel();
    }

    private void ToggleAutoRotate()
    {
        autoRotateEnabled = !autoRotateEnabled;
        UpdateAutoRotateButtonVisuals();
    }

    private void ResetModelTransform()
    {
        yawOffsetDegrees = 0f;
        scaleFactor = 1f;
        ApplyModelTransform();
        UpdateGestureHintLabel();
    }

    private void ResolveModelRoot(GameObject stage)
    {
        if (stage == null)
            return;

        Transform stageTransform = stage.transform;
        Transform candidate = null;
        for (int i = 0; i < stageTransform.childCount; i++)
        {
            Transform child = stageTransform.GetChild(i);
            if (child == null)
                continue;

            bool isEditorPreview = child.name.IndexOf("GroundPlaneReference", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isEditorPreview)
            {
                candidate = child;
                break;
            }
        }

        if (candidate == null)
            return;

        if (modelRoot != candidate)
        {
            modelRoot = candidate;
            baseLocalPosition = modelRoot.localPosition;
            baseLocalRotation = modelRoot.localRotation;
            baseLocalScale = modelRoot.localScale.sqrMagnitude > 1e-6f ? modelRoot.localScale : Vector3.one;
        }

        ApplyModelTransform();
    }

    private void ApplyModelTransform()
    {
        if (modelRoot == null)
            return;

        modelRoot.localScale = baseLocalScale * scaleFactor;
        modelRoot.localPosition = ComputeScaledLocalPosition(baseLocalPosition, scaleFactor);
        modelRoot.localRotation = baseLocalRotation * Quaternion.Euler(0f, yawOffsetDegrees, 0f);
    }

    private static bool TryGetInitialTapPosition(out Vector2 position)
    {
        var touchscreen = Touchscreen.current;
        if (touchscreen != null)
        {
            if (touchscreen.primaryTouch.press.wasPressedThisFrame)
            {
                position = touchscreen.primaryTouch.position.ReadValue();
                return true;
            }

            position = Vector2.zero;
            return false;
        }

        var mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame)
        {
            position = mouse.position.ReadValue();
            return true;
        }

        position = Vector2.zero;
        return false;
    }

    private bool IsPointerOverControl(Vector2 screenPosition)
    {
        var eventSystem = EventSystem.current;
        if (eventSystem == null)
            return false;

        uiHits.Clear();
        var pointer = new PointerEventData(eventSystem) { position = screenPosition };
        eventSystem.RaycastAll(pointer, uiHits);
        for (int i = 0; i < uiHits.Count; i++)
        {
            if (uiHits[i].gameObject != null && uiHits[i].gameObject.GetComponentInParent<Selectable>() != null)
                return true;
        }

        return false;
    }

    private void PlaceInFallbackMode()
    {
        var stage = positioning != null ? positioning.AnchorStage : null;
        var cam = Camera.main;
        if (stage == null || cam == null)
            return;

        var observerHandler = stage.GetComponent<DefaultObserverEventHandler>();
        if (observerHandler != null)
            observerHandler.enabled = false;
        stage.enabled = false;

        var renderers = stage.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            bool isEditorPreview = renderers[i].name.IndexOf("GroundPlaneReference", StringComparison.OrdinalIgnoreCase) >= 0;
            renderers[i].enabled = !isEditorPreview;
        }

        var colliders = stage.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = true;

        var camTransform = cam.transform;
        var flatForward = Vector3.ProjectOnPlane(camTransform.forward, Vector3.up);
        if (flatForward.sqrMagnitude < 0.001f)
            flatForward = Vector3.ProjectOnPlane(camTransform.up, Vector3.up);
        if (flatForward.sqrMagnitude < 0.001f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        var virtualGround = new Plane(Vector3.up, camTransform.position + Vector3.down * 0.85f);
        var ray = new Ray(camTransform.position, camTransform.forward);
        Vector3 targetPosition;
        if (virtualGround.Raycast(ray, out float enter) && enter >= 0.5f && enter <= 2.2f)
            targetPosition = ray.GetPoint(enter);
        else
            targetPosition = camTransform.position + flatForward * 1.1f + Vector3.down * 0.35f;

        stage.transform.position = targetPosition;
        stage.transform.rotation = Quaternion.LookRotation(-flatForward, Vector3.up);
        ShowDescription(stage.gameObject);
    }

    private void ShowPlacementPrompt(HitTestResult hit)
    {
        if (hit == null)
            return;

        lastAutomaticHit = hit;
        lastHitTime = Time.unscaledTime;

        if (placed)
            return;

        hasDetectedSurface = true;
        SetInfo("Permukaan terdeteksi. Sentuh layar untuk menempatkan model.");
    }

    private void RecordHit(HitTestResult hit)
    {
        receivedHit = hit != null;
    }

    private void ShowDescription(GameObject stage)
    {
        bool firstPlacement = !placed;
        placed = true;
        ResolveModelRoot(stage);

        if (firstPlacement)
            ignoreTouchesUntilAllReleased = true;

        if (controlsRoot != null)
            controlsRoot.SetActive(true);

        UpdateAutoRotateButtonVisuals();
        UpdateGestureHintLabel();
        SetInfo(description);
    }

    private void SetInfo(string message)
    {
        if (info != null)
            info.text = message;
    }

    private void CreateInteractionUi()
    {
        uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        overlayCanvasObject = new GameObject("Kontrol Model 3D", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = overlayCanvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 19;

        var scaler = overlayCanvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(720, 1280);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        safeArea = new GameObject("Area Aman Model", typeof(RectTransform)).GetComponent<RectTransform>();
        safeArea.SetParent(overlayCanvasObject.transform, false);
        safeArea.anchorMin = Vector2.zero;
        safeArea.anchorMax = Vector2.one;
        safeArea.offsetMin = Vector2.zero;
        safeArea.offsetMax = Vector2.zero;

        controlsRoot = new GameObject("Kontrol Interaksi", typeof(RectTransform));
        var controlsRect = controlsRoot.GetComponent<RectTransform>();
        controlsRect.SetParent(safeArea, false);
        controlsRect.anchorMin = Vector2.zero;
        controlsRect.anchorMax = Vector2.one;
        controlsRect.offsetMin = Vector2.zero;
        controlsRect.offsetMax = Vector2.zero;

        CreateButton(controlsRect, "Auto Putar", new Vector2(0, 1), new Vector2(108, -56), new Vector2(176, 68),
            AccentColor, ToggleAutoRotate, out autoRotateButtonImage, out autoRotateButtonLabel);

        CreateButton(controlsRect, "Reset", new Vector2(0, 1), new Vector2(270, -56), new Vector2(128, 68),
            ButtonColor, ResetModelTransform, out _, out _);

        var hintObject = new GameObject("Petunjuk Gestur", typeof(RectTransform), typeof(Image));
        var hintRect = hintObject.GetComponent<RectTransform>();
        hintRect.SetParent(controlsRect, false);
        hintRect.anchorMin = new Vector2(0.5f, 0f);
        hintRect.anchorMax = new Vector2(0.5f, 0f);
        hintRect.anchoredPosition = new Vector2(0f, 142f);
        hintRect.sizeDelta = new Vector2(540f, 44f);
        var hintBg = hintObject.GetComponent<Image>();
        hintBg.color = PanelColor;
        hintBg.raycastTarget = false;

        gestureHintLabel = CreateLabel(hintRect, string.Empty, 20, FontStyle.Normal);
        gestureHintLabel.rectTransform.offsetMin = new Vector2(14f, 4f);
        gestureHintLabel.rectTransform.offsetMax = new Vector2(-14f, -4f);

        UpdateAutoRotateButtonVisuals();
        UpdateGestureHintLabel();
        controlsRoot.SetActive(false);
    }

    private void CreateButton(RectTransform parent, string caption, Vector2 anchor, Vector2 position, Vector2 size,
        Color color, UnityAction action, out Image image, out Text label)
    {
        var buttonObject = new GameObject(caption, typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = buttonObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        image = buttonObject.GetComponent<Image>();
        image.color = color;

        var button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(action);

        label = CreateLabel(rect, caption, 24, FontStyle.Bold);
    }

    private Text CreateLabel(RectTransform parent, string caption, int fontSize, FontStyle style)
    {
        var label = new GameObject("Teks", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
        label.rectTransform.SetParent(parent, false);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = Vector2.zero;
        label.rectTransform.offsetMax = Vector2.zero;
        label.text = caption;
        label.font = uiFont;
        label.fontSize = fontSize;
        label.fontStyle = style;
        label.alignment = TextAnchor.MiddleCenter;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 14;
        label.resizeTextMaxSize = fontSize;
        label.color = Color.white;
        label.raycastTarget = false;
        return label;
    }

    private void UpdateAutoRotateButtonVisuals()
    {
        if (autoRotateButtonImage != null)
            autoRotateButtonImage.color = autoRotateEnabled ? AccentColor : ButtonColor;

        if (autoRotateButtonLabel != null)
            autoRotateButtonLabel.text = autoRotateEnabled ? "Putar: ON" : "Putar: OFF";
    }

    private void UpdateGestureHintLabel()
    {
        if (gestureHintLabel == null)
            return;

        int zoomPercent = Mathf.RoundToInt(scaleFactor * 100f);
        gestureHintLabel.text = $"Geser 1 jari: Putar 360°  •  Cubit 2 jari: Zoom {zoomPercent}%";
    }

    private void UpdateSafeArea()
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
}
