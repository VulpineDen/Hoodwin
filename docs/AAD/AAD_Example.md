# How Hoodwin used AAD for version 0.8.0

The 0.8.0 redesign made it easier for players to choose a chat and configure the overlay. One task had two visible outcomes. Players could read what each setting did and see the connection status on whichever provider card they selected. The project was still called GameFox when this task began.

## 1. Open the version

The engineer opened a **Version Thread** for 0.8.0 and worked with the coordinating agent to agree on the goals, task order and acceptance criteria. The Git branch `codex/v0.8.0` started from `v0.5.0` on `main`. The team used GitHub for pull requests and built the C# application locally on Windows with the .NET SDK and Visual Studio build tools.

The coordinator kept two kinds of local records outside Git. Under `docs/versions/0.8.0/`, `ROADMAP.md` held the version plan and the status of each task. Each file in `tasks/` was a task card. The card for task 12 included a screenshot of the **Auto-scroll** hint and one of the ChatGPT status line. Those gave the engineer and agent a concrete reference for each change.

## 2. Hand one task to a new chat

When the preceding task was accepted, the coordinator prepared the assignment below. The engineer opened a **Task Thread** and pasted it as the first message. This is a shortened English translation.

> This is the Task Thread for GameFox 0.8.0/12. Give Preferences hints a consistent appearance and give the Codex, Hermes and OpenClaw cards the same status line as ChatGPT.
>
> Start from `4eea024` on `codex/v0.8.0`. The requirements, screenshots and acceptance criteria are in `docs/versions/0.8.0/tasks/12-preferences-help-provider-cards.md`.
>
> Read the card, inspect the current UI and propose an approach. Wait for my confirmation before implementing it.

## 3. Investigate and agree on the change

The task agent compared all four Preferences tabs. It proposed giving all 25 settings a short hint like the one under **Auto-scroll**, with room for the text to wrap at narrow widths. In the launcher, the agent found that the application already knew the selected provider's status. The orange text that displayed it lived inside the ChatGPT card. Moving that line into the shared layout would make it visible for every provider.

One case needed a decision. If a player edited a gateway address, the status from the old address could mislead them. In the same reply, the engineer settled what the card should say and authorized implementation. This is the English translation.

> Yes, I confirm the approach. For an edited address, show **Access not checked** until the player presses **Test**. Go ahead with the implementation and run the checks you proposed.

## 4. Build, check and hand back the result

The agent implemented the changes and built a local Windows x64 Release. At the minimum Preferences width, one saved-history label was cut off. The agent fixed it to wrap and checked the layout again. In a local test with two simulated Hermes chats, the first assistant's name disappeared when the chat changed. The card showed **Connecting**, then **Assistant · Nova** when the second chat confirmed the name.

The engineer confirmed that the original assignment was complete. A return message for that work could read as follows.

> Accepted the Preferences hints and provider status changes at `cedf65b`. All 25 settings have visible help. All four provider cards show the current status. Preferences passed 124/124 checks and launcher setup passed 393/393. The provider checks used local fixtures. Full regression is still due on the version candidate.

The engineer takes the handoff back to the Version Thread. There the coordinator checks the agreed revision and confirms that the working tree has no outstanding task changes, records the engineer's decision in the local roadmap and proposes the next task. The engineer chooses when to start it.

## 5. Accept the version and merge it into main

Once all 13 tasks were complete, the engineer initiated full regression on the version candidate, `94a305c`. The x64 Release build succeeded and all 2,161 checks passed across 44 groups. The engineer accepted Hoodwin 0.8.0 and asked the coordinator to update the shared documentation and prepare the pull request.

The coordinator opened GitHub pull request #2 for review. The only changes since the tested candidate were updates to four documentation files, including the changelog. The engineer then authorized the merge into `main` and the `v0.8.0` tag. The tag points to the merge commit, `a6d2e01`. The engineer decides separately whether to publish release downloads. [Hoodwin 0.8.0 changelog](../../CHANGELOG.md#080--2026-12-07)

[Back to the AAD introduction](README.md) · [Read AAD Revision 1](AAD_Revision_1.md)
