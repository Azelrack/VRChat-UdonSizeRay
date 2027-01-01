using System;
using Azelrack.CommonTools;
using TMPro;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace Azelrack.SizeRay
{
    [RequireComponent(typeof(VRCPickup))]
    [RequireComponent(typeof(Animator))]
    [UdonBehaviourSyncMode(BehaviourSyncMode.Continuous)]
    public class SizeRayScript : SizeUdonSharpBehaviour
    {
        #region Constants

        /// <summary>
        /// Defines a minimum for an input to be pressed without the script taking it in consideration.
        /// Nice to avoid accidental push, especially for people with stick drifts.
        /// </summary>
        private const float VR_POWER_INPUT_THRESHOLD = 0.5f;

        /// <summary>
        /// Limits target scan refresh rate, to have a bit of mercy for potato computers.
        /// Whatever you do to this value, the maximum will be limited player's framerate.
        /// </summary>
        private const float TARGET_SCAN_REFRESH_RATE = 0.1f; // 10 times a second

        /// <summary>
        /// How often we will send a network event to tell target the ray is still active.
        /// Security to avoid for the target to stay stuck in scaling in case of network issues/missed event.
        /// </summary>
        private const float TARGET_NETWORK_RATE = 1f; // Every 1 sec

        /// <summary>
        /// Represents the width of the simulated collider when player is at <see cref="_referenceSize"/>.
        /// </summary>
        private const float BASE_COLLIDER_WIDTH = 0.5f;

        /// <summary>
        /// Represents the minimum width the collider can shrink.
        /// </summary>
        private const float MIN_COLLIDER_WIDTH = 0.3f;

        /// <summary>
        /// Minimum latency between the ray being triggered and the moment target receives it.
        /// Obviously some players will have more or less, this is used as a rough estimate.
        /// </summary>
        private const float VRC_BASE_LATENCY = 0.5f;

        /// <summary>
        /// Speed at which we increase/decrease power when player keeps stick up/down.
        /// </summary>
        private const float VERTICAL_INPUT_POWER_SPEED = 0.25f;

        #endregion

        #region Fields

        // Scale sync
        [UdonSynced]
        private Vector3 _defaultScale;
        [UdonSynced]
        private Vector3 _currentScale = Vector3.one;
        private float _lastRayScaleSync;

        // User settings
        private int _currentMode = 0;
        private int _currentPower = 1;
        private float _lastVrVerticalInput;

        // Auto set dependencies.
        private VRCPickup _vrcPickup;
        private Animator _animator;

        // Ray usage
        private VRCPlayerApi _holder;
        private VRCPlayerApi _target;
        private bool _isRayActive = false;
        private float _lastTargetRefreshTick = 0;

        // Size display estimation
        private float _lastSizeTickDisplay = 0;
        private float _targetOriginalSize = -1f;
        private float _targetEstimatedSize = 0f;
        private float _rayStopped = 0f;
        private float _lastSentRay;

        #endregion

        #region Customizable Settings

        [Header("--- Size Ray Config ---")]
        [Tooltip("Adapts the Ray's size to the player currently holding it.")]
        [SerializeField] private bool _adaptiveSize = true;

        [Tooltip("Select the layers that will block ray targetting. If no layer is selected, the ray will be able to target players through walls.")]
        [SerializeField] private LayerMask _detectorBlockingLayers;

        [Tooltip("The minimum size the ray will shrink a player. "
            + "SDK recommends 0.2min (20cm), in practice you can go down as 0.1 (10cm) before your players will start to have issues. "
            + "0.05f should be ok, but never go below that, as they might not just get physics issues, but can also get stuck by the SDK!")]
        [SerializeField] private float _minimumSize = 0.05f;

        [SerializeField]
        [Tooltip("When players get smaller than 0.4m, their camera near plane will get adjusted to avoid their own body to clip in their camera. " +
            "Side effect to this option is that small players may see the distant environment disappearing, and may encounter some issues with distant light sources.")]
        private bool _autoAdjustCameraNearClipPlane = true;

        [Header("--- Debug ---")]
        [Tooltip("Draws in editor raycast gizmos.")]
        [SerializeField] private bool _debugGizmos = false;
        private Vector3 _closestPointA;
        private Vector3 _closestPointB;
        private Vector3 _closestPointC;

        [Tooltip("Only used to debug the left hand in editor, do not check this for your world.")]
        [SerializeField] private bool _forceLeftHandDisplay = false;

        #endregion

        #region Dependencies

        [Header("--- Dependencies ---")]
        [SerializeField] private Transform _respawnTransform;

        [SerializeField] private TMP_Text _textMode;
        [SerializeField] private TMP_Text _textTarget;
        [SerializeField] private TMP_Text _textTargetSize;
        [SerializeField] private TMP_Text _textUser;
        [SerializeField] private TMP_Text _powerText;
        [SerializeField] private TMP_Text _latencyText;

        [SerializeField] private AudioSource _audioSource;
        [SerializeField] private Transform _raycastEmission;
        [SerializeField] private SizeRayTargetScript _sizeRayTarget;
        [SerializeField] private Camera _scannerCamera;
        [SerializeField] private Shader _redShader;
        [SerializeField] private GameObject _uiObject;

        #endregion

        #region Properties

        private bool IsLocalPlayerHolding => _holder != null && _holder.isLocal;

        private bool IsTargetObstructed
        {
            get => _animator.GetBool("IsObstructed");
            set => _animator.SetBool("IsObstructed", value);
        }

        private bool IsRayActive
        {
            get => _isRayActive;
            set
            {
                _animator.SetBool("IsRayActive", value);
                _isRayActive = value;
            }
        }

        public float MinimumSize => _minimumSize;

        public bool AutoAdjustCameraNearClipPlane => _autoAdjustCameraNearClipPlane;

        #endregion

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

        private void FixedUpdate()
        {
            // Estimate target current size for a fluid display, as Udon takes a lot of time to diffuse size change events on network.
            // Stays in fixed update to ensure size estimates stays constant with target.
            if (_target != null
                && IsRayActive
                && Time.time - _lastSizeTickDisplay > SizeRayTargetScript.SIZE_CHANGE_RATE_SEC
                && _sizeRayTarget._TryGetNewSize(_currentMode, _currentPower, _targetEstimatedSize, out float newSize))
            {
                SetTargetSize(newSize);
                _TryPublishDebug($"TARGET CHANGE: Size Estimate in FixedUpdate {newSize}");
                _lastSizeTickDisplay = Time.time;
            }
        }

        private void Update()
        {
            // Skip any process if holder is not local player to save resources
            if (!IsLocalPlayerHolding)
                return;

            // Process desktop controls
            var mouseWheel = Input.GetAxis("Mouse ScrollWheel");
            if (mouseWheel > 0f)
                ChangePower(1);
            else if (mouseWheel < 0f)
                ChangePower(-1);
            if (Input.GetKeyDown(KeyCode.M))
                ChangeMode(_currentMode < 1 ? 1 : -1);

            // Target refresh, doesn't need to be in fixed update, we don't care if a frame is missed.
            if (!IsRayActive && _holder != null && Time.time - _lastTargetRefreshTick > TARGET_SCAN_REFRESH_RATE)
            {
                TrySetTarget();
                _lastTargetRefreshTick = Time.time;
            }

            // During size transfert, smoothly move local player toward the desired size
            if (IsRayActive && _currentMode == 1 && _targetOriginalSize > 0)
            {
                var sizeTransfertdiff = _targetOriginalSize - _targetEstimatedSize;
                var localPlayerHeight = Networking.LocalPlayer.GetAvatarEyeHeightAsMeters();
                var heightLerp = Mathf.Lerp(localPlayerHeight, localPlayerHeight + sizeTransfertdiff, Time.deltaTime);
                // Never shrink below 1cm, as the SDK will bug below that and lock the player resize.
                heightLerp = Mathf.Max(heightLerp, _minimumSize);
                Networking.LocalPlayer.SetAvatarEyeHeightByMeters(heightLerp);
                _sizeRayTarget.TryAdjustCameraPane(heightLerp);
            }

            if (IsRayActive && Time.time - _lastSentRay >= TARGET_NETWORK_RATE && Utilities.IsValid(_target))
                SendRay();

            if (transform.localScale != _currentScale && Time.time - _lastRayScaleSync > TARGET_NETWORK_RATE)
            {
                _currentScale = transform.localScale;
                _lastRayScaleSync = Time.time;
            }

            if (!CanExchangeWork())
                StopRay();
        }

        private void OnDisable() => StopRay();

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

        public override void OnDeserialization()
        {
            if (transform.localScale != _currentScale)
                transform.localScale = _currentScale;
        }

        public override void InputLookVertical(float value, UdonInputEventArgs args)
        {
            if (IsLocalPlayerHolding
                && Math.Abs(value) > VR_POWER_INPUT_THRESHOLD
                && Time.time - _lastVrVerticalInput > VERTICAL_INPUT_POWER_SPEED
                && Utilities.IsValid(Networking.LocalPlayer)
                && Networking.LocalPlayer.IsUserInVR())
            {
                _lastVrVerticalInput = Time.time;
                ChangePower(value < 0 ? -1 : 1);
            }
            if (IsLocalPlayerHolding && value == 0 && _lastTargetRefreshTick > 0)
                _lastTargetRefreshTick = 0;
        }

        public override void InputUse(bool value, UdonInputEventArgs args)
        {
            if (!IsLocalPlayerHolding)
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

        /// <summary>
        /// Good to note that OnPickup is only called on the local player.
        /// </summary>
        public override void OnPickup()
        {
            _uiObject.SetActive(true);

            if (!Utilities.IsValid(_vrcPickup.currentPlayer))
                return;

            if (_defaultScale == Vector3.zero)
                _defaultScale = transform.localScale;

            SetHolder(_vrcPickup.currentPlayer);
            AdaptToHolderSize();

            // Auto adjust to left/right handed players
            _animator.SetBool("IsLeftHanded", _vrcPickup.currentHand == VRC_Pickup.PickupHand.Left || _forceLeftHandDisplay);
            _animator.SetBool("IsInHand", true);
        }

        /// <summary>
        /// Good to note that OnDrop is only called on the local player.
        /// </summary>
        public override void OnDrop()
        {
            _uiObject.SetActive(false);
            if (Utilities.IsValid(_holder) && _holder.isLocal)
                StopRay();
            SetHolder(null);
            _animator.SetBool("IsInHand", false);
        }

        public override void OnAvatarEyeHeightChanged(VRCPlayerApi player, float prevEyeHeightAsMeters)
        {
            // When ray is active we use latency compensation instead of OnAvatarEyeHeightChanged that has a 1/1.5sec delay
            if (!IsRayActive && player == _target && Time.time - _rayStopped > 2f)
            {
                var playerSize = player.GetAvatarEyeHeightAsMeters();
                SetTargetSize(playerSize);
                _TryPublishDebug($"TARGET CHANGE: Real size in OnAvatarEyeHeightChanged {playerSize}");
            }

            if (player == _holder)
                AdaptToHolderSize();
        }

        protected override void OnFirstPlayerConnected(VRCPlayerApi player)
        {
            base.OnFirstPlayerConnected(player);
            if (_defaultScale == Vector3.zero)
            {
                _defaultScale = transform.localScale;
                _PublishDebug($"Ray default scale:{_defaultScale}");
            }
        }

        #endregion

        #region Collider Simulation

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

            // We don't want small players to have impossible to target bounds
            var sizeRatio = Mathf.Max(_GetSizeRatio(player.GetAvatarEyeHeightAsMeters()), MIN_COLLIDER_WIDTH);

            var targetInRange = horizontalDistance < BASE_COLLIDER_WIDTH * sizeRatio
                && verticalDistance < BASE_COLLIDER_WIDTH * sizeRatio;
            if (!targetInRange)
            {
                IsTargetObstructed = false;
                return false;
            }

            var targetVisible = IsPointVisible(closestPointLine2);
            IsTargetObstructed = !player.isLocal && !targetVisible;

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

        #endregion

        #region Target Management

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
                _TryPublishDebug($"Target removed");
            }

            if (Utilities.IsValid(newTarget) && newTarget != _target)
            {
                _target = newTarget;
                _textTarget.text = newTarget.displayName;
                _latencyText.text = "";
                SetTargetSize(newTarget.GetAvatarEyeHeightAsMeters());
                _TryPublishDebug($"TARGET CHANGE: Real size in SetTarget {newTarget.GetAvatarEyeHeightAsMeters()}");
                _animator.SetBool("HasTarget", true);
                _TryPublishDebug($"Target set to {newTarget.playerId}");
            }
        }

        private void SetTargetSize(float size)
        {
            size = Mathf.Max(size, _minimumSize);
            _textTargetSize.text = $"{size:F2}m";
            _targetEstimatedSize = size;
        }

        #endregion

        #region Ray Operation

        private bool CanExchangeWork()
        {
            // Don't exchange when there nothing to exchange
            if (_currentMode == 1 && _currentPower > 0 && Networking.LocalPlayer.GetAvatarEyeHeightAsMeters() <= _minimumSize)
                return false;
            if (_currentMode == 1 && _currentPower < 0 && _targetEstimatedSize <= _minimumSize)
                return false;
            return true;
        }

        private void FireRay()
        {
            if (IsRayActive || !Utilities.IsValid(_target) || !CanExchangeWork())
                return;
            _animator.SetBool("IsCharging", true);
            SendRay();
            _TryPublishDebug($"Fire Ray #{_holder.playerId} -> #{_target.playerId}");
            _targetOriginalSize = _target.GetAvatarEyeHeightAsMeters();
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
            IsRayActive = true;
            _lastSentRay = Time.time;
        }

        private void StopRay()
        {
            if (!IsRayActive || _target == null)
                return;
            _animator.SetBool("IsCharging", false);
            _TryPublishDebug($"Stop Ray #{_holder.playerId} -> #{_target.playerId}");
            _sizeRayTarget.SendCustomNetworkEvent(
                NetworkEventTarget.All,
                nameof(_sizeRayTarget.StopRay),
                _holder.playerId,
                _target.playerId
            );
            IsRayActive = false;
            _rayStopped = Time.time;
            _targetOriginalSize = -1;
        }

        private void SetHolder(VRCPlayerApi newHolder)
        {
            if (Utilities.IsValid(newHolder))
            {
                if (_holder == null || _holder != newHolder)
                {
                    Networking.SetOwner(newHolder, gameObject);
                    _holder = newHolder;
                    _textUser.text = $"USER: {newHolder.displayName}";
                }
            }
            else
            {
                if (IsRayActive)
                    StopRay();
                _holder = null;
                _textUser.text = "NO USER";
            }
        }

        private void AdaptToHolderSize()
        {
            if (_holder == null || !_adaptiveSize)
                return;
            transform.localScale = _defaultScale * _GetSizeRatio(_holder.GetAvatarEyeHeightAsMeters());
        }

        private void UpdateModeDescription()
        {
            switch (_currentMode)
            {
                case 0:
                    _textMode.text = $"{(_currentPower > 0 ? "Grow" : "Shrink")}";
                    break;
                case 1:
                    _textMode.text = $"{(_currentPower > 0 ? "Give Size" : "Steal Size")}";
                    break;
            }
        }

        private void ChangeMode(int increment)
        {
            var newMode = Mathf.Clamp(_currentMode + increment, 0, 1);
            if (newMode == _currentMode)
                return;

            _currentMode = Mathf.Clamp(_currentMode + increment, 0, 1);
            _animator.SetInteger("SelectedMode", _currentMode);
            _audioSource.Play();
            UpdateModeDescription();
            if (IsRayActive && Utilities.IsValid(_target))
                SendRay();
        }

        private void ChangePower(int increment)
        {
            var newPower = Mathf.Clamp(_currentPower + increment, -3, 3);
            if (newPower == 0)
                newPower += increment;
            if (_currentPower == newPower)
                return;

            _currentPower = newPower;
            UpdateModeDescription();
            _powerText.text = _currentPower.ToString();
            _audioSource.Play();
            if (IsRayActive && Utilities.IsValid(_target))
                SendRay();
        }

        /// <summary>
        /// Receive from <see cref="SizeRayTargetScript"/> their current size periodically to avoid estimate to drift.
        /// </summary>
        [NetworkCallable(10)]
        public void ReceiveSizeSync(int targetID, float currentSize, double lastTick)
        {
            if (!Utilities.IsValid(Networking.LocalPlayer) || !Utilities.IsValid(_target))
                return;
            if (targetID != _target.playerId)
                return;

            if (!IsRayActive)
            {
                SetTargetSize(currentSize);
                return;
            }

            var latency = Networking.CalculateServerDeltaTime(Networking.GetServerTimeInSeconds(), lastTick);
            _latencyText.text = $"{latency * 1000:F0}ms";

            // Calculate how much the size changed since the network event has been sent.
            // Keep in mind that there is a difference between the desired rate, and the real rate applied by FixedUpdate,
            // as it runs at 50hz and creates a delay each tick. This is why we try here to calculate the amount of real ticks that happened
            // since the sync has been sent.
            var tickInterval = Mathf.Ceil(SizeRayTargetScript.SIZE_CHANGE_RATE_SEC / Time.fixedDeltaTime) * Time.fixedDeltaTime;
            var ticksToApply = (float)(latency / tickInterval);
            if (_sizeRayTarget._TryGetNewSize(_currentMode, _currentPower, currentSize, out float newSize))
            {
                var difference = newSize - currentSize;
                _targetEstimatedSize = difference * ticksToApply + currentSize;
                _lastSizeTickDisplay = Time.time;
                SetTargetSize(_targetEstimatedSize);
            }
        }

        #endregion

        #region Buttons

        public void _Respawn()
        {
            if (_respawnTransform == null)
            {
                Debug.LogWarning($"Size ray has no {nameof(_respawnTransform)}");
                return;
            }
            transform.position = _respawnTransform.position;
            transform.rotation = _respawnTransform.rotation;
            transform.localScale = _defaultScale;
        }

        public void _ModeUp() => ChangeMode(1);
        public void _ModeDown() => ChangeMode(-1);

        public void _PowerUp() => ChangePower(1);
        public void _PowerDown() => ChangePower(-1);

        #endregion
    }
}