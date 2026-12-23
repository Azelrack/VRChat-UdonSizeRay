using Azelrack.CommonTools;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;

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
        public const float SIZE_CHANGE_RATE_SEC = 0.1f; // 10 times a second

        #region Fields

        [UdonSynced]
        private bool _playerCanRescale;

        private bool _scriptChangedScalingAllowed = false;

        [Header("--- Dependency ---")]
        [SerializeField]
        private SizeRayScript _sizeRayScript;

        private double _lastSizeTick = 0;
        private VRCPlayerApi _currentRayUser = null;
        private int _currentMode = 0;
        private int _currentPower = 0;
        private float _lastReceivedRay;

        #endregion

        #region Unity Messages

        private void OnDisable() => ForceStop(true);

        private void FixedUpdate()
        {
            // Stays in fixed update to ensure size estimates stays constant for holder.
            if (_currentRayUser == null || Time.time - _lastSizeTick < SIZE_CHANGE_RATE_SEC)
                return;
            if (_TryGetNewSize(_currentMode, _currentPower, Networking.LocalPlayer.GetAvatarEyeHeightAsMeters(), out float newSize))
                Networking.LocalPlayer.SetAvatarEyeHeightByMeters(newSize);
            _lastSizeTick = Time.time;
        }

        private void Update()
        {
            // Ray sends events every 1 sec, if we did not received a stop ray event in the last 2 sec,
            // we consider there might be a network issue and stop the ray effect to avoid target to get stuck resizing.
            if (_currentRayUser != null && Time.time -_lastReceivedRay > 2f)
                ForceStop(false);
        }

        #endregion

        protected override void OnFirstPlayerConnected(VRCPlayerApi player)
        {
            base.OnFirstPlayerConnected(player);
            _playerCanRescale = player.GetManualAvatarScalingAllowed();
        }

        private float GetPowerMultiplier(int currentPower)
        {
            switch (currentPower)
            {
                case -5: return -0.05f;
                case -4: return -0.02f;
                case -3: return -0.01f;
                case -2: return -0.005f;
                case -1: return -0.001f;
                case 1: return 0.001f; // 0.01%
                case 2: return 0.005f;
                case 3: return 0.01f;
                case 4: return 0.02f;
                case 5: return 0.05f;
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

            if (_playerCanRescale)
            {
                _scriptChangedScalingAllowed = true;
                Networking.LocalPlayer.SetManualAvatarScalingAllowed(false);
            }
            _TryPublishDebug($"Received ray from #{rayUserID} {_currentRayUser.displayName}");
        }

        [NetworkCallable]
        public void StopRay(int rayUserID, int targetID)
        {
            if (_currentRayUser != null && targetID == Networking.LocalPlayer.playerId && _currentRayUser.playerId == rayUserID)
            {
                _TryPublishDebug($"Received stop ray from #{rayUserID} {_currentRayUser.displayName}");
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

            // Checking if local player is valid to avoid creating errors when local player is leaving and world unloads them.
            if (_playerCanRescale && Utilities.IsValid(Networking.LocalPlayer) && _scriptChangedScalingAllowed)
            {
                _scriptChangedScalingAllowed = false;
                Networking.LocalPlayer.SetManualAvatarScalingAllowed(true);
            }
        }
    }
}