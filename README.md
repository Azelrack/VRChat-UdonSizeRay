# VRChat-UdonSizeRay
Shrink/Grow/Size Steal ray with funny options !

**There is no AI generated code or assets in this project, everything is human made.**

## Project status
This project is a Work In Progress, and absolutely not ready for use in your worlds.

Current features might lock players in resize, cause client crash, etc

## Planned features

### Done
#### Ray Features
- [X] Point at players of any size even when Udon can't detect collision.
- [X] Shrink or Grow a target.
- [X] Steal or Give Size.
- [X] Estimate target size change without additional network calls.
- [X] UI to switch between modes and power.
- [X] Adapt ray size to holder.
- [X] Size transfert uses lag anticipation logic.
- [X] Periodic communication between ray and target and stop resizing if communication is lost.
- [X] Screen adapts to left & right handed people.
- [X] Target stays locked as long as the ray is used on them.
- [X] Target size estimate based on real latency between players.
- [X] Synchronize local scale.
#### Player Config - World Menu
- [X] Opt-out menu (can be converted in op-in by changing the default toggle value).
- [X] Respawn button.
- [X] Disable SFX option.
- [X] Allow multiple instance of this prefab per world.

### To Do (in priority order)
- [ ] UI reacts when exchanging size but there is nothing else ot exchange.
- [ ] Self mode.
- [ ] Adapt screen tilt to player mode (VR/Desktop), or make it follow the player's head.
- [ ] Tutorial display with VR & Desktop controls.
- [ ] Show instance Max/Min height if enforced.
- [ ] Ray VFX from nose to target (probably a glowing line)
- [ ] Disable VFX option.
- [ ] Show obstructing environment on the screen.
- [ ] Shader transparency.
- [ ] Accurate size stealing/giving
- [ ] 日本語訳

### Maybe
- [ ] Size lock.

### Known issues
- Can't shrink player beneath 2cm (too slow to notice).
- When the player that holds the ray changes too much of size, the ray offset is not recalculated (VRCPickup issue).

**I am actively working on it and a first alpha release should be in december!**

## Interesting stuff
### Target System
Natively with Udon the only way to detect collision with player is by using their OnPlayerCollision/OnPlayerTrigger methods, that are based on the PlayerController capsule, a 1m tall object that doesn't scales with players.

For a size ray this is a big issue, that would mean for targetting a 100m tall player, you would need to aim at a minuscule capsule somewhere at their feet (if they're standing). Plus, this Capsule is insensitive to RayCasts.

This is why the Size Ray has its own implementation of a RayCast! It virtually calculates a box that goes from the players' head to between their feet, draws a fake RayCast with maths to detect if we're "touching" this virtual collider.

For players this means natural aim, they point the ray at someone, whatever their size, they are detected, even FBT users in awkward positions.

<img width="422" height="428" alt="collider" src="https://github.com/user-attachments/assets/69f47881-7d10-41d5-b8ee-28ce2c72a948" />

### Latency compensation


## Debug
As only the local player can move himself, the pickup system relies on network events, **you cannot properly test it in the editor**, even with VRC's ClientSim.

That means testing it will require using the Build & Test/Reload and VRC Quick launcher to have clients with their own local context.
