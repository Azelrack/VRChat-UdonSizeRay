
using System;
using UdonSharp;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;

public class SizeRayScript : UdonSharpBehaviour
{
    private VRCPlayerApi _playerHolding;

    /// <summary>
    /// Defines a minimum for an input to be pressed without the script taking it in consideration.
    /// Nice to avoid accidental push, especially for people with stick drifts.
    /// </summary>
    private float _inputTreshold = 0.5f;

    [SerializeField] private VRCPickup _vrcPickup;

    #region Udon Events

    public override void InputMoveHorizontal(float value, UdonInputEventArgs args)
    {
        if (Networking.LocalPlayer == _playerHolding && Math.Abs(value) > 0.5)
            ChangeMode(value < 0);

    }

    private void ChangeMode(bool left)
    {
    }


    public override void OnPickup()
    {
        if (_vrcPickup.currentPlayer != Networking.LocalPlayer)
            return;
        Networking.LocalPlayer.TakeOwnership(gameObject);
        _playerHolding = Networking.LocalPlayer;
    }

    public override void OnDrop()
    {
        base.OnDrop();
        _playerHolding = null;
    }

    #endregion
}
