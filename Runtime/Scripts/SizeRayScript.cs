using System;
using TMPro;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDK3.Data;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;

public class SizeRayScript : UdonSharpBehaviour
{
    /// <summary>
    /// Defines a minimum for an input to be pressed without the script taking it in consideration.
    /// Nice to avoid accidental push, especially for people with stick drifts.
    /// </summary>
    private readonly float INPUT_THRESHOLD = 0.5f;
    private readonly float RAYCAST_POINT_DISTANCE = 1f;
    private DataList _playersInTrigger = new();
    private DataList _objectsInTrigger = new();

    private VRCPlayerApi _playerHolding;
    private VRCPlayerApi _target;
    private RaycastHit _lastRayHit;

    [Tooltip("Adapts the Ray's size to the player's.")]
    [SerializeField] private bool _adaptiveSize;

    [Header("--- Debug ---")]
    [Tooltip("Draws in editor raycast gizmos.")]
    [SerializeField] private bool _debugMode = false;
    [SerializeField] private int _currentMode = 0;
    [SerializeField] private int _currentPower;
    [SerializeField] private TMP_Text _debugDisplay;

    [Header("--- Dependencies ---")]
    [SerializeField] private VRCPickup _vrcPickup;
    [SerializeField] private Animator _animator;
    [SerializeField] private TMP_Text _textMode;
    [SerializeField] private TMP_Text _textTarget;
    [SerializeField] private TMP_Text _textUser;
    [SerializeField] private AudioSource _audioSource;
    [SerializeField] private Transform _raycastEmission;

    private bool LocalPlayerHolding => Networking.LocalPlayer == _playerHolding;
    private int TargetID => _target != null ? _target.playerId : -1;

    #region Unity Messages

    private void FixedUpdate()
    {
        if (_playerHolding != null)
            SetTarget(TryGetTarget());
    }

    private void OnDrawGizmos()
    {
        if (!_debugMode)
            return;
        Gizmos.color = Color.green;
        Gizmos.DrawRay(_raycastEmission.position, _raycastEmission.forward * 20f);
        Gizmos.color = Color.white;
        // Gizmos.DrawRay(_raycastEmission.position, _lastRayHit.point);
        if (_target != null)
            Gizmos.DrawRay(_lastRayHit.point, _target.GetPosition());
    }

    private void OnTriggerEnter(Collider other)
    {
        if (_debugMode && _debugDisplay != null)
        {
            _objectsInTrigger.Add(other.gameObject.name);
            PrintTriggerDebug();
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (_debugMode && _debugDisplay != null)
        {
            _objectsInTrigger.Remove(other.gameObject.name);
            PrintTriggerDebug();
        }
    }

    private void PrintTriggerDebug()
    {
        string inTrigger = "";
        for (int i = 1; i < _objectsInTrigger.Count; i++)
            inTrigger += "\n" + _objectsInTrigger[i];
        _debugDisplay.text = inTrigger;
    }

    #endregion

    #region Udon Events

    public override void InputMoveHorizontal(float value, UdonInputEventArgs args)
    {
        if (LocalPlayerHolding && args.handType == HandType.RIGHT && Math.Abs(value) > INPUT_THRESHOLD)
            ChangeMode(value < 0 ? -1 : 1);
    }

    public override void InputMoveVertical(float value, UdonInputEventArgs args)
    {
        if (LocalPlayerHolding && args.handType == HandType.RIGHT && Math.Abs(value) > INPUT_THRESHOLD)
            ChangePower(value < 0 ? -1 : 1);
    }

    public override void InputUse(bool value, UdonInputEventArgs args)
    {

    }

    public override void OnPickup()
    {
        if (_vrcPickup.currentPlayer == Networking.LocalPlayer)
            SetHolder(Networking.LocalPlayer);
    }

    public override void OnDrop()
    {
        base.OnDrop();
        _playerHolding = null;
    }

    #endregion

    #region Methods

    public override void OnPlayerTriggerEnter(VRCPlayerApi player)
    {
        _playersInTrigger.Add(player.playerId);
        SetTarget(TryGetTarget());
        Debug.Log($"Enter {TargetID}:{player.playerId}");
    }

    public override void OnPlayerTriggerExit(VRCPlayerApi player)
    {
        if (_playersInTrigger.Contains(player.playerId))
            _playersInTrigger.Remove(player.playerId);
        if (TargetID == player.playerId)
            SetTarget(TryGetTarget());
        Debug.Log($"Exit {TargetID}:{player.playerId}");
    }

    public override void OnPlayerLeft(VRCPlayerApi player)
    {
        if (TargetID == player.playerId)
            SetTarget(TryGetTarget());
    }

    private VRCPlayerApi TryGetTarget()
    {
        VRCPlayerApi closestPlayer = null;
        float closestPlayerDistance = 0f;
        foreach (DataToken id in _playersInTrigger.ToArray())
        {
            var player = VRCPlayerApi.GetPlayerById(id.Int);
            var distance = Vector3.Distance(transform.position, player.GetPosition());
            if (closestPlayer == null || distance < closestPlayerDistance)
            {
                closestPlayer = player;
                closestPlayerDistance = distance;
            }
        }
        return closestPlayer;
    }

    // private VRCPlayerApi TryGetTarget()
    // {
    //     if (Physics.Raycast(_raycastEmission.position, _raycastEmission.forward, out _lastRayHit, float.PositiveInfinity))
    //     {
    //         foreach (VRCPlayerApi player in VRCPlayerApi.GetPlayers())
    //         {
    //             if (!Utilities.IsValid(player))
    //                 continue;

    //             var playerPos = player.GetPosition();
    //             var hitPoint = new Vector3(_lastRayHit.point.x, 0, _lastRayHit.point.z);
    //             var playerPoint = new Vector3(playerPos.x, 0, playerPos.z);

    //             if (Vector3.Distance(hitPoint, playerPoint) < RAYCAST_POINT_DISTANCE)
    //                 return player;
    //         }
    //     }
    //     return null;
    // }

    // private bool CheckBoneProximity(Vector3 hitPoint, VRCPlayerApi player)
    // {
    //     for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
    //     {
    //         var bonePos = player.GetBonePosition((HumanBodyBones)i);

    //         if (Vector3.Distance(bonePos, hitPoint) < RAYCAST_POINT_DISTANCE)
    //             return true;
    //     }
    //     return false;
    // }

    private void SetTarget(VRCPlayerApi target)
    {
        if (Utilities.IsValid(target) && TargetID != target.playerId)
        {
            _target = target;
            _textTarget.text = $"TARGET: {target.displayName} - {target.GetAvatarEyeHeightAsMeters()}m";
        }
        else
        {
            _target = null;
            _textTarget.text = "NO TARGET";
        }
    }

    private void SetHolder(VRCPlayerApi holder)
    {
        if (Utilities.IsValid(holder) && _playerHolding != holder)
        {
            Networking.SetOwner(holder, gameObject);
            _playerHolding = holder;
            _textUser.text = $"USER: {holder.displayName}";
        }
        else
        {
            _playerHolding = null;
            _textUser.text = "NO USER";
        }
    }

    private void ChangeMode(int movement)
    {
        _currentMode = Mathf.Clamp(movement + movement, 0, 1);
        _animator.SetInteger("SelectedMode", _currentMode);
        _audioSource.Play();
        switch (_currentMode)
        {
            case 0:
                _textMode.text = "Resize Mode";
                break;
            case 1:
                _textMode.text = "Exchange Mode";
                break;
        }
    }

    private void ChangePower(int movement)
    {
        _currentPower = Mathf.Clamp(movement + movement, 0, 1);
        _animator.SetInteger("SelectedPower", _currentPower);
        _audioSource.Play();
    }

    #endregion
}
