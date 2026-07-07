# Cutscene Progress Timer

Dalamud plugin that shows a top-screen progress bar during unskippable MSQ roulette cutscenes.

The plugin detects the current territory and Dalamud cutscene conditions. It starts a timer on each cutscene edge and saves observed durations per duty/cutscene index so the estimates can be calibrated after real runs.

Commands:

- `/cpt` or `/cpt status` - show current state.
- `/cpt debug` - print default timers and recent observed cutscene lengths.
- `/cpt reset` - reset the current duty's cutscene counter.

The plugin is active while loaded. Disable or unload it in Dalamud to stop it.

Current tracked territory IDs:

- `1043` - Castrum Meridianum
- `1044` - the Praetorium
- `1048` - the Porta Decumana
