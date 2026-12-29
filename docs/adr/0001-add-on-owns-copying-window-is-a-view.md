# The add-on owns copying; the window is only a view

Copying belongs to the add-on, which lives as long as NinjaTrader does, and the window only displays and controls it. Closing the window therefore leaves active Copy Groups copying, after a warning, and reopening it shows the same live state. We chose this over tying copying to the window, as the V5 indicator tied it to its chart, because an accidental close would leave Followers with open positions and working orders that nothing manages.

## Consequences

- Copying can run with nothing visible on screen, so the log files must be enough to reconstruct what happened.
- Copy Groups and settings are saved in the add-on's own file. The workspace remembers only the window's placement, so switching workspaces never changes which accounts are copied.
- Copying always starts off after NinjaTrader restarts or the add-on reloads.
