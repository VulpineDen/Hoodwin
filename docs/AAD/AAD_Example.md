# AAD in practice with Hoodwin 0.8.0

A player could glance at the ChatGPT card in Hoodwin's launcher and see the connection status in orange. On the Codex, Hermes and OpenClaw cards, that line was missing. Preferences had a similar gap. **Auto-scroll** explained what it did, but several settings on the same tab had no hint.

Task 12 of Hoodwin 0.8.0 called for a short explanation under each of the 25 settings and a consistent status line across all four providers. Making room for the text was only part of the work. What should that line say when a player edits a gateway address they have already tested?

## 1. Agree on what the player should see

The engineer opened a **Version Thread** to plan 0.8.0 with a coordinating agent. They agreed on the release goals, task order and acceptance criteria. The team built the C# application locally on Windows with .NET and Visual Studio build tools. Each task started from the preceding task's accepted commit on `codex/v0.8.0`, a Git branch created from `main` at `v0.5.0`.

The coordinator kept the roadmap and task cards outside Git, under `docs/versions/0.8.0/`. Two screenshots in the card for task 12 showed what success would look like. One showed the hint beneath **Auto-scroll**, visible without hovering. The other showed the status line on the ChatGPT card. The engineer and coordinator also agreed on a requirement that a screenshot alone could never verify. After a player switched chats, the new selection must never display the previous assistant's name.

## 2. Open a Task Thread for investigation

Once the engineer accepted the preceding task at `4eea024`, the coordinator prepared the assignment and the engineer used it to open a **Task Thread**. The following is an abbreviated example of that handoff.

> Start task 0.8.0/12 from `4eea024` on `codex/v0.8.0`. Use the Auto-scroll hint and the ChatGPT status line as the references for Preferences and the other provider cards. The screenshots and acceptance criteria are in `docs/versions/0.8.0/tasks/12-preferences-help-provider-cards.md`.
>
> Inspect the current UI and propose an approach. Wait for my confirmation before implementing it.

## 3. Decide what an edited address means

In the launcher code, the agent found that Hoodwin already calculated the selected provider's status. The orange line disappeared because it was drawn inside the ChatGPT card. The agent proposed moving it into the shared layout, where all four cards could use the existing connection state and the assistant name verified for the current conversation.

That design exposed a gap in the rules. Suppose a player tests one Hermes or OpenClaw gateway, then edits the address. The successful check belongs to the old address. Carrying **Signed in** forward would imply that Hoodwin had checked the new one. The agent raised the case before changing the code. The engineer chose **Access not checked** for the edited address. It would stay on the card until **Test** started a new check. With that rule settled, the engineer explicitly authorized the implementation and the proposed checks.

## 4. Try the narrow window and switch chats

The agent connected the shared status line to the launcher's existing state and added the missing hints across the four Preferences tabs. In the local x64 Release build, narrowing Preferences to its minimum width exposed a defect that counting the hints would have missed. The label for saving history was cut off. The agent changed it to wrap and checked that the whole label was readable.

In a local Hermes fixture, the first chat identified its assistant as **Fixture Hermes**. The test switched to a second chat and held its handshake open. During that pause the old name was gone and the card read **Connecting**. Once the handshake completed, the card read **Assistant · Nova**. A check of the final name alone would have passed even if the old name had stayed on screen until Nova appeared.

The engineer confirmed that the original assignment was complete at `cedf65b`. A condensed return message for that work could read as follows.

> Accepted the Preferences hints and provider status line at `cedf65b`. Preferences passed **124/124** checks and launcher setup passed **393/393**. The provider checks used local fixtures. Full regression is still due on the version candidate.

The engineer carried the outcome back to the Version Thread. The coordinator checked the accepted revision and working tree, recorded the engineer's decision in `ROADMAP.md` and proposed the next task.

## 5. Take the version through regression and review

After all 13 tasks were complete, the engineer initiated full regression on candidate `94a305c`. The Windows x64 Release build succeeded, and **2,161 checks passed across 44 groups**. With that evidence the engineer accepted 0.8.0 and asked the coordinator to update the shared documentation and prepare the pull request.

The coordinator opened GitHub pull request #2 for review. Four documentation files, including the changelog, accounted for the difference between the tested candidate and the PR head. The engineer authorized the merge into `main` and the release tag. The tag `v0.8.0` identifies the merge commit, `a6d2e01`. Publishing release downloads is a separate decision for the engineer. [Hoodwin 0.8.0 changelog](../../CHANGELOG.md#080--2026-12-07)

The engineer could leave the shared layout and the mid-handshake test to the agent. What the code could never settle was what Hoodwin should tell a player about an untested address. Under AAD, the agent brought that choice back to the engineer while it could still shape the design. By the time the engineer accepted the change, **Access not checked** had an agreed meaning and a tested commit in which to verify it.

[Back to the AAD introduction](README.md) · [Read AAD Revision 1](AAD_Revision_1.md)
