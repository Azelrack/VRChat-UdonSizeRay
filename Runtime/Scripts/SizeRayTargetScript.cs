using Azelrack.CommonTools;
using UnityEngine;
using VRC.SDK3.Rendering;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

namespace Azelrack.SizeRay
{
    /// <summary>
    /// This script controls the scaling from the ray's target logic.
    /// It is executed by the local player, as only the local player can manage its own size.
    /// </summary>
    public class SizeRayTargetScript : SizeUdonSharpBehaviour
    {
        /// <summary>
        /// Controls how much time per second we compute the size.
        /// </summary>
        public const float SIZE_CHANGE_RATE_SEC = 0.03333f; // 30hz but processed at 25hz because of FixedUpdate rate

        /// <summary>
        /// Synchronizes current size with ray script, to reduce the size estimation shift on ray.
        /// </summary>
        public const float SIZE_SYNC_RATE = 0.2f; // Five times per second

        private const float CAMERA_NEAR_PLANE_SMALL = 0.001f;

        private const float CAMERA_NEAR_PLANE_BIG = 0.05f;

        #region Fields

        [Header("--- Dependency ---")]
        [SerializeField]
        private SizeRayScript _sizeRayScript;

        private VRCPlayerApi _currentRayUser = null;
        private float _lastSizeTick = 0;
        private float _lastSizeSync = 0;
        private int _currentMode = 0;
        private int _currentPower = 0;
        private float _lastReceivedRay;

        /// <summary>
        /// Last assigned size by a ray action.
        /// </summary>
        private float _lastSetSize;

        #endregion

        public float MinimumSize => _sizeRayScript.MinimumSize;

        public bool AutoAdjustCameraNearClipPlane => _sizeRayScript.AutoAdjustCameraNearClipPlane;

        #region Unity Messages

        private void OnDisable() => ForceStop(true);

        private void FixedUpdate()
        {
            // Stays in fixed update to ensure size estimates stays constant for holder.
            if (_currentRayUser == null || Time.time - _lastSizeTick < SIZE_CHANGE_RATE_SEC)
                return;
            if (_TryGetNewSize(_currentMode, _currentPower, Networking.LocalPlayer.GetAvatarEyeHeightAsMeters(), out float newSize))
            {
                newSize = Mathf.Max(newSize, MinimumSize);
                // Never shrink below 1cm, as the SDK will bug below that and lock the player resize.
                Networking.LocalPlayer.SetAvatarEyeHeightByMeters(newSize);
                _lastSetSize = newSize;
                TryAdjustCameraPane(newSize);
            }
            _lastSizeTick = Time.time;
        }

        private void Update()
        {
            // Ray sends events every 1 sec, if we did not received a stop ray event in the last 2 sec,
            // we consider there might be a network issue and stop the ray effect to avoid target to get stuck resizing.
            if (_currentRayUser != null && Time.time -_lastReceivedRay > 2f)
                ForceStop(false);

            // Synchronize current size with ray script to avoid size estimate to drift.
            if (Time.time - _lastSizeSync >= SIZE_SYNC_RATE)
            {
                SendSizeSync();
                _lastSizeSync = Time.time;
            }
        }

        #endregion

        /// <summary>
        /// Synchronize current size with ray script to avoid size estimate to drift.
        /// </summary>
        private void SendSizeSync()
        {
            if (!Utilities.IsValid(Networking.LocalPlayer) || !Utilities.IsValid(_currentRayUser))
                return;
            _sizeRayScript.SendCustomNetworkEvent(
                NetworkEventTarget.Others,
                nameof(_sizeRayScript.ReceiveSizeSync),
                Networking.LocalPlayer.playerId,
                _lastSetSize,
                Networking.GetServerTimeInSeconds()
            );
        }

        /// <summary>
        /// How much the different ray power modes will affect resize speed.
        /// </summary>
        private float GetPowerMultiplier(int currentPower)
        {
            switch (currentPower)
            {
                case -3: return -0.05f;
                case -2: return -0.02f;
                case -1: return -0.01f;
                case 1: return 0.01f;
                case 2: return 0.02f;
                case 3: return 0.05f;
                default: return 0f;
            }
        }

        public bool _TryGetNewSize(int currentMode, int currentPower, float currentHeight, out float newSize)
        {
            newSize = currentHeight;
            switch (currentMode)
            {
                case 0: // Resize
                case 1: // Exchange
                    newSize = currentHeight + currentHeight * GetPowerMultiplier(currentPower);
                break;
            }
            return newSize != currentHeight;
        }

        public override void OnPlayerLeft(VRCPlayerApi player)
        {
            if (player == _currentRayUser && Utilities.IsValid(Networking.LocalPlayer))
                StopRay(_currentRayUser.playerId, Networking.LocalPlayer.playerId);
        }

        public override void OnAvatarEyeHeightChanged(VRCPlayerApi player, float prevEyeHeightAsMeters)
        {
            base.OnAvatarEyeHeightChanged(player, prevEyeHeightAsMeters);
            if (_currentRayUser == null && player.isLocal)
                _lastSetSize = player.GetAvatarEyeHeightAsMeters();
        }

        public void TryAdjustCameraPane(float currentHeight)
        {
            // Adjust camera near clip plane to avoid clipping issues when very small.
            if (AutoAdjustCameraNearClipPlane)
            {
                if (currentHeight < 0.4f && VRCCameraSettings.ScreenCamera.NearClipPlane != CAMERA_NEAR_PLANE_SMALL)
                    VRCCameraSettings.ScreenCamera.NearClipPlane = CAMERA_NEAR_PLANE_SMALL;
                else if (currentHeight > 0.4f && VRCCameraSettings.ScreenCamera.NearClipPlane != CAMERA_NEAR_PLANE_BIG)
                    VRCCameraSettings.ScreenCamera.NearClipPlane = CAMERA_NEAR_PLANE_BIG;
            }
        }

        [NetworkCallable]
        public void ReceiveRay(int mode, int power, int rayUserID, int targetID)
        {
            if (targetID != Networking.LocalPlayer.playerId)
                return;
            if (_currentRayUser != null && _currentRayUser.playerId != rayUserID)
                StopRay(_currentRayUser.playerId, targetID);

            // Check user validity in case they left/crashed in the meantime after firing.
            var rayUser = VRCPlayerApi.GetPlayerById(rayUserID);
            if (!Utilities.IsValid(rayUser))
                return;

            _currentRayUser = rayUser;
            _currentMode = mode;
            _currentPower = power;
            _lastReceivedRay = Time.time;

            _TryPublishDebug($"Received ray from #{rayUserID} {_currentRayUser.displayName}");

            // Immeditaly sync size in case the ray user makes a series of small inputs.
            SendSizeSync();
        }

        [NetworkCallable]
        public void StopRay(int rayUserID, int targetID)
        {
            if (_currentRayUser != null && targetID == Networking.LocalPlayer.playerId && _currentRayUser.playerId == rayUserID)
            {
                _TryPublishDebug($"Received stop ray from #{rayUserID} {_currentRayUser.displayName}");
                SendSizeSync();
                ForceStop(true);
            }
        }

        /// <summary>
        /// Callable to ensure during development nobody stays stuck.
        /// </summary>
        [NetworkCallable]
        public void ForceStop(bool isInternal)
        {
            if (!isInternal && _currentRayUser != null)
                Debug.LogWarning($"Force stop has been triggered to protect user {Networking.LocalPlayer.playerId} against infinite size change, "+
                 "probably caused by a network issue.");
            _currentRayUser = null;
        }
    }
}