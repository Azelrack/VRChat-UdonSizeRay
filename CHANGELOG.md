# Changelog

## 0.1.1
### New
- Target stays locked as long as the ray is used on them.
- Respawn button in world menu.
- Ray size is synchronized between players.
- Customizable minimum size option, always enforced to avoid players getting stuck.
- Customizable auto adjust camera clip pane option, for small players to stay able to interact with UI.
- Can't use size steal/give mode if there is nothing to steal/give.
### Change
- Increased refresh rate on target side to 25hz, for resize to feel more fluid.
- Removed the old power 1 and 2, as they were too weak to be useful, there is now just 3 power modes.
- Raised SFX volume that we couldn't even hear ingame.
- Removed the option to lock target's ability to change their size when under the effect of the ray, as it can cause a lot of issues with other world scripts.

## 0.1.0
### New
- Size Ray model.
- Detect when Size Ray is aimed at a player, even if they're gigantic.
- Shrink or Grow a target.
- See target size changing live.
- Anticipate size change latency (it's not perfect, but helps).
- Use size latency size prediction to keep size transferts smooth.
- Automated release pipeline.
- Adapt ray size to holder.
- Respect world's scaling settings allowance.
- Periodic communication between ray and target and stop resizing if communication is lost.
- Screen adapts to left & right handed people.
- Targets can't resize when the ray is used on them.
- Op-out menu for ray/targetting and SFX.