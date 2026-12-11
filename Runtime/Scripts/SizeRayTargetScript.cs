
using Azelrack.CommonTools;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon;

namespace Azelrack.SizeRay
{
    public class SizeRayTargetScript : SizeUdonSharpBehaviour
    {
        private const int REFRESH_MILLISEC = 100; // 10 times a second
        private double _lastSizeTick = 0;
        private VRCPlayerApi _currentRayUser = null;
        private int _currentMode = 0;
        private int _currentPower = 0;

        private void FixedUpdate()
        {
            if (_currentRayUser == null || Time.time - _lastSizeTick > REFRESH_MILLISEC)
                return;
            var currentHeight = Networking.LocalPlayer.GetAvatarEyeHeightAsMeters();
            switch (_currentMode)
            {
                case 0: // Resize
                case 1: // Exchange
                    Networking.LocalPlayer.SetAvatarEyeHeightByMeters(currentHeight + currentHeight * GetPowerMultiplier());
                break;
            }
            _lastSizeTick = Time.time;
        }

        private float GetPowerMultiplier()
        {
            switch (_currentPower)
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

        public override void OnPlayerLeft(VRCPlayerApi player)
        {
            if (player == _currentRayUser)
                StopRay(_currentRayUser.playerId, Networking.LocalPlayer.playerId);
        }


        [NetworkCallable]
        public void ReceiveRay(int mode, int power, int rayUserID, int targetID)
        {
            if (targetID != Networking.LocalPlayer.playerId)
                return;
            if (_currentRayUser != null && _currentRayUser.playerId != rayUserID)
                StopRay(_currentRayUser.playerId, targetID);
            _currentRayUser = VRCPlayerApi.GetPlayerById(rayUserID);
            _currentMode = mode;
            _currentPower = power;
            Networking.LocalPlayer.SetManualAvatarScalingAllowed(false);
            TryPublishDebug($"Received ray from #{rayUserID} {_currentRayUser.displayName}");
        }

        [NetworkCallable]
        public void StopRay(int rayUserID, int targetID)
        {
            if (_currentRayUser != null && targetID == Networking.LocalPlayer.playerId && _currentRayUser.playerId == rayUserID)
            {
                TryPublishDebug($"Received stop ray from #{rayUserID} {_currentRayUser.displayName}");
                _currentRayUser = null;
                Networking.LocalPlayer.SetManualAvatarScalingAllowed(true);
            }
        }
    }
}