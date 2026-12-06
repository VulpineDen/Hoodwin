# Child overlay probe

This standalone Windows experiment hosts a WPF chat in a synthetic game's client area. The game and chat run in different processes. The third visible role is the comparison application for Alt+Tab. It runs in its own process as well. The prototype uses synthetic text and has no GameFox project reference.

## Run it

Open `artifacts/child-overlay-probe/ChildOverlayProbe.exe`. To rebuild it from the repository root, run `dotnet publish tests/ChildOverlayProbe/ChildOverlayProbe.csproj -c Release -o artifacts/child-overlay-probe`.

1. Click the green **Alt+Tab companion**. Click the chat's text field inside the synthetic game and type a short draft. Tap Alt+Tab once. Check whether the green window comes forward. Tap Alt+Tab again and check the draft.
2. Click **Freeze game for 7 seconds**. The synthetic game's clock stops. For the first two seconds leave the mouse alone and watch the numbered reply lines.
3. While the clock is still stopped, click the chat's text field once. Watch whether new numbers appear before the game resumes. Repeat the freeze without clicking to compare.

Closing the synthetic game ends the run. Each launch creates a timestamped folder under `runs` beside the executable. The logs separate numbers produced by the background source, updates applied by WPF and marker changes independently observed on the desktop. The marker encodes the low eight bits of the reply sequence and updates alongside the text. An unreadable or obscured marker cannot establish a frozen frame. Only the length of the draft is logged.
