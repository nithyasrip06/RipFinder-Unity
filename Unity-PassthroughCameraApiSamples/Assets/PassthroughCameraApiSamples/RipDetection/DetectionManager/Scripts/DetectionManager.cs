// Copyright (c) Meta Platforms, Inc. and affiliates.

using System.Collections;
using System.Collections.Generic;
using Meta.XR.Samples;
using UnityEngine;
using UnityEngine.Events;
using Unity.Sentis;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class RipFinderDetectionManager : MonoBehaviour
    {
        [SerializeField] private WebCamTextureManager m_webCamTextureManager;
        [SerializeField] private LiveSnapshotPanel m_liveSnapshotPanel;

        [Header("Controls configuration")]
        [SerializeField] private OVRInput.RawButton m_actionButton = OVRInput.RawButton.A;

        [Header("Ui references")]
        [SerializeField] private DetectionUiMenuManager m_uiMenuManager;

        [Header("Placement configureation")]
        [SerializeField] private GameObject m_spwanMarker;
        [SerializeField] private EnvironmentRayCastSampleManager m_environmentRaycast;
        [SerializeField] private float m_spawnDistance = 0.25f;
        [SerializeField] private AudioSource m_placeSound;

        [Header("Sentis inference ref")]
        [SerializeField] private SentisInferenceRunManager m_runInference;
        [SerializeField] private SentisInferenceUiManager m_uiInference;
        [Space(10)]
        public UnityEvent<int> OnObjectsIdentified;

        [SerializeField] private ModelAsset m_modelMedium;
        [SerializeField] private ModelAsset m_modelNano;
        [SerializeField] private ModelAsset m_modelDualClass;
        private enum ModelType { Medium, Nano, Dual }
        private ModelType currentModel = ModelType.Medium;
        private bool usingMedium = true;

        // B button toggles the safety poster + NOAA forecast together.
        private ForecastWebView m_forecastWebView;
        private bool m_postersVisible = false;

        private bool m_isPaused = true;
        public bool IsPaused => m_isPaused;
        private List<GameObject> m_spwanedEntities = new();
        private bool m_isStarted = false;
        private bool m_isSentisReady = false;
        private float m_delayPauseBackTime = 0;

        #region Unity Functions
        private void Awake()
        {
            // OVRManager.display is null in the Editor when no headset is connected.
            if (OVRManager.display != null)
            {
                OVRManager.display.RecenteredPose += CleanMarkersCallBack;
            }
        }

        private IEnumerator Start()
        {
            // Wait until Sentis model is loaded
            var sentisInference = FindAnyObjectByType<SentisInferenceRunManager>();
            while (!sentisInference.IsModelLoaded)
            {
                yield return null;
            }
            m_isSentisReady = true;
            if (m_liveSnapshotPanel != null) m_liveSnapshotPanel.gameObject.SetActive(true);

            m_runInference.SetModel(m_modelMedium, "YOLOv8-medium");
            m_uiMenuManager.UpdateLabelInformation();

            m_forecastWebView = FindAnyObjectByType<ForecastWebView>();
        }

        private void ToggleModel()
        {
            currentModel = (ModelType)(((int)currentModel + 1) % 3);
            
            switch (currentModel)
            {
                case ModelType.Medium:
                    m_runInference.SetModel(m_modelMedium, "YOLOv8-medium");
                    break;
                case ModelType.Nano:
                    m_runInference.SetModel(m_modelNano, "YOLOv8-nano");
                    break;
                case ModelType.Dual:
                    m_runInference.SetModel(m_modelDualClass, "YOLOv8-dual");
                    break;
            }

            Debug.Log($"Switched to {currentModel}");
            m_uiMenuManager.UpdateLabelInformation();
        }

        // B button: reveal or hide the safety poster and NOAA forecast together.
        // (Model switching formerly on B is unused; call ToggleModel() to restore.)
        private void TogglePosters()
        {
            m_postersVisible = !m_postersVisible;
            if (m_uiInference != null) m_uiInference.SetPosterVisible(m_postersVisible);
            if (m_forecastWebView != null) m_forecastWebView.Show(m_postersVisible);
            Debug.Log($"[RipFinder] Posters visible: {m_postersVisible}");
        }

        private void Update()
        {
            // Get the WebCamTexture CPU image
            var hasWebCamTextureData = m_webCamTextureManager.WebCamTexture != null;

            if (!m_isStarted)
            {
                // Manage the Initial Ui Menu
                if (hasWebCamTextureData && m_isSentisReady)
                {
                    Debug.Log("[RipFinderDetectionManager] Starting UI menu and inference system.");
                    m_uiMenuManager.OnInitialMenu(m_environmentRaycast.HasScenePermission());
                    m_isStarted = true;
                }
            }
            else
            {
                if (OVRInput.GetDown(OVRInput.RawButton.B) || Input.GetKeyDown(KeyCode.B))
                {
                    TogglePosters();
                }
                // A-button 3D markers are disabled: detections carry no real world
                // position (WorldPos is a placeholder), and rips at a beach are
                // beyond the depth sensor's range. See SpwanCurrentDetectedObjects.
                // Cooldown for the A button after return from the pause menu
                m_delayPauseBackTime -= Time.deltaTime;
                if (m_delayPauseBackTime <= 0)
                {
                    m_delayPauseBackTime = 0;
                }
            }

            // Not start a sentis inference if the app is paused or we don't have a valid WebCamTexture
            if (m_isPaused || !hasWebCamTextureData)
            {
                if (m_isPaused)
                {
                    // Set the delay time for the A button to return from the pause menu
                    m_delayPauseBackTime = 0.1f;
                }
                return;
            }

            // Run a new inference when the current inference finishes
            if (!m_runInference.IsRunning())
            {
                m_runInference.RunInference(m_webCamTextureManager.WebCamTexture);
            }
        }
        #endregion

        #region Marker Functions
        /// <summary>
        /// Clean 3d markers when the tracking space is re-centered.
        /// </summary>
        private void CleanMarkersCallBack()
        {
            foreach (var e in m_spwanedEntities)
            {
                Destroy(e, 0.1f);
            }
            m_spwanedEntities.Clear();
            OnObjectsIdentified?.Invoke(-1);
        }
        /// <summary>
        /// Spwan 3d markers for the detected objects
        /// </summary>
        private void SpwanCurrentDetectedObjects()
        {
            var count = 0;
            foreach (var box in m_uiInference.BoxDrawn)
            {
                if (PlaceMarkerUsingEnvironmentRaycast(box.WorldPos, box.ClassName))
                {
                    count++;
                }
            }
            if (count > 0)
            {
                // Play sound if a new marker is placed.
                m_placeSound.Play();
            }
            OnObjectsIdentified?.Invoke(count);
        }

        /// <summary>
        /// Place a marker using the environment raycast
        /// </summary>
        private bool PlaceMarkerUsingEnvironmentRaycast(Vector3? position, string className)
        {
            // Check if the position is valid
            if (!position.HasValue)
            {
                return false;
            }

            // Check if you spanwed the same object before
            var existMarker = false;
            foreach (var e in m_spwanedEntities)
            {
                var markerClass = e.GetComponent<DetectionSpawnMarkerAnim>();
                if (markerClass)
                {
                    var dist = Vector3.Distance(e.transform.position, position.Value);
                    if (dist < m_spawnDistance && markerClass.GetYoloClassName() == className)
                    {
                        existMarker = true;
                        break;
                    }
                }
            }

            if (!existMarker)
            {
                // spawn a visual marker
                var eMarker = Instantiate(m_spwanMarker);
                m_spwanedEntities.Add(eMarker);

                // Update marker transform with the real world transform
                eMarker.transform.SetPositionAndRotation(position.Value, Quaternion.identity);
                eMarker.GetComponent<DetectionSpawnMarkerAnim>().SetYoloClassName(className);
            }

            return !existMarker;
        }
        #endregion

        #region Public Functions
        /// <summary>
        /// Pause the detection logic when the pause menu is active
        /// </summary>
        public void OnPause(bool pause)
        {
            m_isPaused = pause;
        }
        #endregion
    }
}
