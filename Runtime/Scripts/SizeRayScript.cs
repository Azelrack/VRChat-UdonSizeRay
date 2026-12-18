using System;
using Azelrack.CommonTools;
using TMPro;
using UdonSharp;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace Azelrack.SizeRay
{
    [RequireComponent(typeof(VRCPickup))]
    [RequireComponent(typeof(Animator))]
    public class SizeRayScript : SizeUdonSharpBehaviour
    {
        #region Constants

        /// <summary>
        /// Defines a minimum for an input to be pressed without the script taking it in consideration.
        /// Nice to avoid accidental push, especially for people with stick drifts.
        /// </summary>
        private const float INPUT_THRESHOLD = 0.5f;

        /// <summary>
        /// Limits target scan refresh rate, to have a bit of mercy for potato computers.
        /// Whatever you do to this value, the maximum will be limited player's framerate.
        /// </summary>
        private const float TARGET_REFRESH_RATE = 0.1f; // 10 times a second

        /// <summary>
        /// Represents the width of the simulated collider.
        /// </summary>
        private const float BASE_MAX_DISTANCE_DETECTION = 0.5f;

        /// <summary>
        /// Minimum latency between the ray being triggered and the moment target receives it.
        /// Obviously some players will have more or less, this is used as a rough estimate.
        /// </summary>
        private const float VRC_BASE_LATENCY = 0.5f;

        #endregion

        #region Fields

        [UdonSynced]
        private Vector3 _defaultScale;
        // User settings
        private int _currentMode = 0;
        private int _currentPower = 1;

        // Auto set dependencies.
        private VRCPickup _vrcPickup;
        private Animator _animator;

        // Ray usage
        private VRCPlayerApi _holder;
        private VRCPlayerApi _target;
        private bool _isRayActive = false;
        private double _lastTargetRefreshTick = 0;

        // Size display estimation
        private double _lastSizeTickDisplay = 0;
        private float _estimatedSize = 0f;
        private float _rayStopped = 0f;

        #endregion

        #region Customizable Settings

        [Tooltip("Adapts the Ray's size to the player currently holding it.")]
        [SerializeField] private bool _adaptiveSize = true;

        [SerializeField] private LayerMask _detectorBlockingLayers;

        [Header("--- Debug ---")]
        [Tooltip("Draws in editor raycast gizmos.")]
        [SerializeField] private bool _debugGizmos = false;
        private Vector3 _closestPointA;
        private Vector3 _closestPointB;
        private Vector3 _closestPointC;

        #endregion

        #region Dependencies

        [Header("--- Dependencies ---")]
        [SerializeField] private TMP_Text _textMode;
        [SerializeField] private TMP_Text _textTarget;
        [SerializeField] private TMP_Text _textTargetSize;
        [SerializeField] private TMP_Text _textUser;
        [SerializeField] private TMP_Text _powerText;

        [SerializeField] private AudioSource _audioSource;
        [SerializeField] private Transform _raycastEmission;
        [SerializeField] private SizeRayTargetScript _sizeRayTarget;
        [SerializeField] private Camera _scannerCamera;
        [SerializeField] private Shader _redShader;
        [SerializeField] private GameObject _uiObject;

        #endregion

        private bool LocalPlayerHolding => _holder != null && _holder.isLocal;


        private bool TargetObstructed
        {
            get => _animator.GetBool("IsObstructed");
            set => _animator.SetBool("IsObstructed", value);
        }

        #region Unity Messages

        private void Start()
        {
            _vrcPickup = GetComponent<VRCPickup>();
            _animator = GetComponent<Animator>();
            _animator.SetInteger("SelectedMode", _currentMode);
            _scannerCamera.SetReplacementShader(_redShader, "");
            UpdateModeDescription();
            _uiObject.SetActive(false);
        }

        private void Update()
        {
            // Skip any process if holder is not local player to save resources
            if (!LocalPlayerHolding)
                return;

            // Process controls
            if (Input.GetAxis("Mouse ScrollWheel") > 0f)
                ChangePower(1);
            else if (Input.GetAxis("Mouse ScrollWheel") < 0f)
                ChangePower(-1);
            if (Input.GetKeyDown(KeyCode.M))
                ChangeMode(_currentMode < 1 ? 1 : -1);

            // Target refresh
            if (_holder != null && Time.time - _lastTargetRefreshTick > TARGET_REFRESH_RATE)
            {
                TrySetTarget();
                _lastTargetRefreshTick = Time.time;
            }

            // Estimate target current size for a fluid display, as Udon takes a lot of time to diffuse size change events on network.
            if (_target != null
                && (_isRayActive || Time.time - _rayStopped < VRC_BASE_LATENCY) // Keep estimate running for 0.5 sec to anticipate latency.
                && Time.time - _lastSizeTickDisplay > SizeRayTargetScript.REFRESH_SEC
                && _sizeRayTarget.TryGetNewSize(_currentMode, _currentPower, _estimatedSize, out float newSize))
            {
                SetTargetSize(newSize);
                _lastSizeTickDisplay = Time.time;
            }
        }

        private void OnDrawGizmos()
        {
            if (!_debugGizmos)
                return;

            // Draw detector ray, it has infinite range, 10 000f is just for display
            Gizmos.color = Color.red;
            Gizmos.DrawRay(_raycastEmission.position, _raycastEmission.forward * 10000f);

            // Draw simulated collider center
            Gizmos.color = Color.magenta;
            foreach (var player in VRCPlayerApi.GetPlayers())
            {
                var playerHeadPos = player.GetBonePosition(HumanBodyBones.Head);
                var leftFootPos = player.GetBonePosition(HumanBodyBones.LeftFoot);
                var rightFootPos = player.GetBonePosition(HumanBodyBones.RightFoot);
                var betweenFeet = Vector3.Lerp(leftFootPos, rightFootPos, 0.5f);
                Gizmos.DrawLine(playerHeadPos, betweenFeet);
            }

            // Draw simulated collisions proximity
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(_closestPointA, _closestPointB);
            Gizmos.DrawLine(_closestPointB, _closestPointC);
        }

        #endregion

        #region Udon Events

        public override void InputMoveVertical(float value, UdonInputEventArgs args)
        {
            if (LocalPlayerHolding && args.handType == HandType.RIGHT && Math.Abs(value) > INPUT_THRESHOLD)
                ChangePower(value < 0 ? -1 : 1);
        }

        public override void InputUse(bool value, UdonInputEventArgs args)
        {
            if (!LocalPlayerHolding)
                return;

            var rightHandValid = args.handType == HandType.RIGHT && _vrcPickup.currentHand == VRC_Pickup.PickupHand.Right;
            var leftHandValid = args.handType == HandType.LEFT && _vrcPickup.currentHand == VRC_Pickup.PickupHand.Left;
            if (!leftHandValid && !rightHandValid)
                return;

            if (value)
                FireRay();
            else
                StopRay();
        }

        public override void InputDrop(bool value, UdonInputEventArgs args)
        {
            StopRay();

            // During development, force stop ensure nobody will stay stuck during tests,
            // just drop the object to stop any ray activity.
            _sizeRayTarget.SendCustomNetworkEvent(
                NetworkEventTarget.All,
                nameof(_sizeRayTarget.ForceStop),
                false
            );
        }

        public override void OnPickup()
        {
            _uiObject.SetActive(true);
            if (!Utilities.IsValid(_vrcPickup.currentPlayer))
                return;
            if (_vrcPickup.currentPlayer.isLocal)
                SetHolder(_vrcPickup.currentPlayer);

            // First pickup will define sync defaults
            Networking.SetOwner(_vrcPickup.currentPlayer, gameObject);
            if (_defaultScale == Vector3.zero)
                _defaultScale = transform.localScale;
            AdaptToHolderSize();

            // Auto adjust to left/right handed players
            _animator.SetBool("LeftHanded", _vrcPickup.currentHand == VRC_Pickup.PickupHand.Left);
        }

        public override void OnDrop()
        {
            _uiObject.SetActive(false);
            if (Utilities.IsValid(_holder) && _holder.isLocal)
                StopRay();
            SetHolder(null);
        }

        public override void OnAvatarEyeHeightChanged(VRCPlayerApi player, float prevEyeHeightAsMeters)
        {
            if (player == _target)
            {
                var playerSize = player.GetAvatarEyeHeightAsMeters();
                SetTargetSize(playerSize);
                if (_isRayActive && _currentMode == 1) // Size steal
                {
                    var diff = prevEyeHeightAsMeters - playerSize;
                    TryPublishDebug($"Size Transfered back {diff}");
                    var localPlayerHeight = Networking.LocalPlayer.GetAvatarEyeHeightAsMeters();
                    Networking.LocalPlayer.SetAvatarEyeHeightByMeters(localPlayerHeight + diff);
                }
            }

            if (player == _holder)
                AdaptToHolderSize();
        }

        #endregion

        #region Methods

        private void AdaptToHolderSize()
        {
            if (_holder == null || !_adaptiveSize)
                return;
            transform.localScale = _defaultScale * GetSizeRatio(_holder.GetAvatarEyeHeightAsMeters());
        }

        private void FireRay()
        {
            if (_isRayActive || !Utilities.IsValid(_target))
                return;
            SendRay();
            TryPublishDebug($"Fire Ray #{_holder.playerId} -> #{_target.playerId}");
            _lastSizeTickDisplay = Time.time + VRC_BASE_LATENCY;
        }

        private void SendRay()
        {
            _sizeRayTarget.SendCustomNetworkEvent(
                NetworkEventTarget.All,
                nameof(_sizeRayTarget.ReceiveRay),
                _currentMode,
                _currentPower,
                _holder.playerId,
                _target.playerId
            );
            _isRayActive = true;
        }

        private void StopRay()
        {
            if (!_isRayActive || _target == null)
                return;
            TryPublishDebug($"Stop Ray #{_holder.playerId} -> #{_target.playerId}");
            _sizeRayTarget.SendCustomNetworkEvent(
                NetworkEventTarget.All,
                nameof(_sizeRayTarget.StopRay),
                _holder.playerId,
                _target.playerId
            );
            _isRayActive = false;
            _rayStopped = Time.time;
        }

        /// <summary>
        /// Checks if <see cref="Vector3"/> <see cref="pos"/> is in the ray's camera field of view,
        /// and not hidden behind an environment element.
        /// </summary>
        private bool IsPointVisible(Vector3 pos)
        {
            if (pos == Vector3.zero)
                return false;

            // Checks if the point is on front of the camera fov and visible withing its bounds
            // TODO: Might be obsolete now with the propper horizontal/vertical check, but it could also avoid drawing a raycast, to investigate
            var viewPortPos = _scannerCamera.WorldToViewportPoint(pos);
            if (viewPortPos.z < 0 || !IsInBounds(viewPortPos.y) || !IsInBounds(viewPortPos.x))
                return false;

            var directionBetween = pos - _scannerCamera.transform.position;
            var distance = Vector3.Distance(_scannerCamera.transform.position, pos);
            return !Physics.Raycast(_scannerCamera.transform.position, directionBetween / distance, out RaycastHit hit, distance, _detectorBlockingLayers)
                || hit.distance > distance - 0.05f;
        }

        /// <summary>
        /// Checks if y/x coordinates is currently visible in camera ViewPort.
        /// </summary>
        private bool IsInBounds(float value) => value > 0 && value < 1;

        /// <summary>
        /// Will create a mathematical bound between a player's head and feet bones, to try and estimate the space they occupy.
        /// </summary>
        /// <remarks>
        /// I had to do this fake collider system because of the VRChat SDK only being capable of detecting the player controller capsule,
        /// and that think doesn't scale: a 100m tall player has a ridiculously small 1m capsule at his feet.
        /// </remarks>
        private bool CheckVirtualBounds(Vector3 detectorA, Vector3 detectorB, VRCPlayerApi player)
        {
            // Using tracker position instead of bone, in case avatar doesn't has a propper head bone
            var playerHeadPos = player.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position;
            var leftFootPos = player.GetBonePosition(HumanBodyBones.LeftFoot);
            var rightFootPos = player.GetBonePosition(HumanBodyBones.RightFoot);
            var secondPos = Vector3.Lerp(leftFootPos, rightFootPos, 0.5f);

            // Support avatars without feet bones
            if (leftFootPos == Vector3.zero || rightFootPos == Vector3.zero)
                secondPos = player.GetBonePosition(HumanBodyBones.Hips);

            // Get distance between detector and virtual collider
            if (!ClosestPointsOnTwoLines(
                    detectorA, detectorB - detectorA, playerHeadPos, secondPos - playerHeadPos,
                    out Vector3 closestPointLine1, out Vector3 closestPointLine2))
                    return false;
            var horizontalDistance = Vector3.Distance(closestPointLine1, closestPointLine2);
            var verticalDistance = ClosestPointOnLineDistance(playerHeadPos, secondPos, closestPointLine2);
            var sizeRatio = GetSizeRatio(player.GetAvatarEyeHeightAsMeters());

            var targetInRange = horizontalDistance < BASE_MAX_DISTANCE_DETECTION * sizeRatio
                && verticalDistance < BASE_MAX_DISTANCE_DETECTION * sizeRatio;
            if (!targetInRange)
            {
                TargetObstructed = false;
                return false;
            }

            var targetVisible = IsPointVisible(closestPointLine2);
            TargetObstructed = !player.isLocal && !targetVisible;

            // Test both vertical and horizontal distance, plus draw a raycast to check if the point is not hidden behind environment.
            return targetInRange && targetVisible;
        }

        /// <summary>
        /// Checks if a point in within the bounds of a segment.
        /// In this case, it ensures the vertical distance is within bounds.
        /// </summary>
        private float ClosestPointOnLineDistance(Vector3 segmentA, Vector3 segmentB, Vector3 point)
        {
            var wander = point - segmentA;
            var span = segmentB - segmentA;
            float t = Vector3.Dot(wander, span) / span.sqrMagnitude;
            t = Mathf.Clamp01(t);
            _closestPointC = segmentA + t * span;
            return Vector3.Distance(_closestPointC, point);
        }

        /// <summary>
        /// Compares two infinite segments to find the smallest segment we can find between them.
        /// In this case, it ensure the horizontal distance is within bounds.
        /// </summary>
        private bool ClosestPointsOnTwoLines(
            Vector3 line1point, Vector3 line1Direction, Vector3 line2point, Vector3 line2Direction,
            out Vector3 closestPointLine1, out Vector3 closestPointLine2)
        {
            closestPointLine1 = Vector3.zero;
            closestPointLine2 = Vector3.zero;

            float a = Vector3.Dot(line1Direction, line1Direction);
            float b = Vector3.Dot(line1Direction, line2Direction);
            float e = Vector3.Dot(line2Direction, line2Direction);
            float d = a * e - b * b;

            if (d != 0.0f) // Lines are not parallel
            {
                Vector3 r = line1point - line2point;
                float c = Vector3.Dot(line1Direction, r);
                float f = Vector3.Dot(line2Direction, r);
                float s = (b * f - c * e) / d;
                float t = (a * f - c * b) / d;

                closestPointLine1 = line1point + line1Direction * s;
                closestPointLine2 = line2point + line2Direction * t;

                // Debug display
                _closestPointA = closestPointLine1;
                _closestPointB = closestPointLine2;

                return true;
            }
            else
                return false;
        }

        /// <summary>
        /// Loops through the player list to find a target that matches the Size Ray detection range.
        /// </summary>
        /// <remarks>
        /// If multiple targets are packed, for performance considerations,
        /// this won't find the "closest" match, just the first target in the list that matches.
        /// </remarks>
        private void TrySetTarget()
        {
            var aim = _raycastEmission.position + _raycastEmission.forward;

            foreach (VRCPlayerApi player in VRCPlayerApi.GetPlayers())
            {
                if (CheckVirtualBounds(_raycastEmission.position, aim, player))
                {
                    SetTarget(player);
                    return;
                }
            }
            if (_target != null)
                SetTarget(null);
        }

        private void SetTarget(VRCPlayerApi newTarget)
        {
            // Ensure any established ray to a target gets properly stopped
            if (newTarget == null || (_target != null && newTarget != _target))
            {
                StopRay();
                _target = null;
                _animator.SetBool("HasTarget", false);
                TryPublishDebug($"Target removed");
            }

            if (Utilities.IsValid(newTarget) && newTarget != _target)
            {
                _target = newTarget;
                _textTarget.text = newTarget.displayName;
                SetTargetSize(newTarget.GetAvatarEyeHeightAsMeters());
                _animator.SetBool("HasTarget", true);
                TryPublishDebug($"Target set to {newTarget.playerId}");
            }
        }

        private void SetTargetSize(float size)
        {
            _textTargetSize.text = $"{size:F2}m";
            _estimatedSize = size;
        }

        private void SetHolder(VRCPlayerApi newHolder)
        {
            if (Utilities.IsValid(newHolder))
            {
                if (_holder == null || _holder == newHolder)
                {
                    Networking.SetOwner(newHolder, gameObject);
                    _holder = newHolder;
                    _textUser.text = $"USER: {newHolder.displayName}";
                }
            }
            else
            {
                if (_isRayActive)
                    StopRay();
                _holder = null;
                _textUser.text = "NO USER";
            }
        }

        private void ChangeMode(int movement)
        {
            _currentMode = Mathf.Clamp(_currentMode + movement, 0, 1);
            _animator.SetInteger("SelectedMode", _currentMode);
            _audioSource.Play();
            UpdateModeDescription();
        }

        private void UpdateModeDescription()
        {
            switch (_currentMode)
            {
                case 0:
                    _textMode.text = $"Resize Mode - {(_currentPower > 0 ? "Growing" : "Shrinking")}";
                    break;
                case 1:
                    _textMode.text = $"Exchange Mode - {(_currentPower > 0 ? "Size Giving" : "Size Stealing")}";
                    break;
            }
        }

        private void ChangePower(int movement)
        {
            _currentPower = Mathf.Clamp(_currentPower + movement, -5, 5);
            if (_currentPower == 0)
            {
                ChangePower(movement);
                return;
            }
            UpdateModeDescription();
            _powerText.text = _currentPower.ToString();
            _audioSource.Play();
        }

        #endregion

        #region Buttons

        private void IncrementMode(int increment)
        {
            _currentMode = Mathf.Clamp(_currentMode + increment, 0, 5);
            if (_isRayActive && Utilities.IsValid(_target))
                SendRay();
        }

        private void IncrementPower(int increment)
        {
            _currentPower = Mathf.Clamp(_currentPower + increment, 0, 5);
            if (_isRayActive && Utilities.IsValid(_target))
                SendRay();
        }

        public void _ModeUp() => IncrementPower(1);
        public void _ModeDown() => IncrementPower(-1);

        public void _PowerUp() => IncrementPower(1);
        public void _PowerDown() => IncrementPower(-1);

        #endregion
    }
}