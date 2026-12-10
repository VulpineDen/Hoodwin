# How Hoodwin 0.8.0 Used AAD

Hoodwin 0.8.0 was developed using **AI-Associated Development (AAD)**. One of its 13 tasks called for clearer hints in Preferences and a consistent status line across four providers. Before implementation began, the engineer had to decide what the launcher should show after a player edited a gateway address they had already tested.

## 1. Planning the version

Development began in a **Version Thread**, where the engineer and coordinating agent agreed on the goals for 0.8.0, divided the work into tasks and established their acceptance criteria.

The coordinator maintained a local `ROADMAP.md` and individual task cards under `docs/versions/0.8.0/`, outside Git. Each card described what needed to change, how success would be verified and what references the task agent could use.

The Git branch `codex/v0.8.0` started from `v0.5.0` on `main`. The C# application was built locally on Windows using the .NET SDK and Visual Studio build tools. As tasks were accepted, their recorded results became the starting point for the next assignment.

## 2. Assigning task 12

Some settings in Preferences already had helpful descriptions. Task 12 called for consistent, visible hints under all **25 settings**, readable even at the minimum window width. The launcher had a similar gap. The ChatGPT card displayed connection status in orange. The Codex, Hermes and OpenClaw cards lacked that line.

The task card used screenshots of the **Auto-scroll** hint and the ChatGPT status line as visual references. It also specified a behavior to verify when switching conversations. The new selection must never display the previous assistant's name.

Once the engineer accepted the preceding task at `4eea024`, the coordinator prepared the assignment. The engineer used it to open a **Task Thread**. Here is an abbreviated example of the handoff.

> Start task 0.8.0/12 from `4eea024` on `codex/v0.8.0`. Make the Preferences hints consistent and bring the ChatGPT status line to the other three provider cards. See `docs/versions/0.8.0/tasks/12-preferences-help-provider-cards.md` for screenshots and acceptance criteria.
>
> Inspect the current implementation and propose an approach. Wait for my confirmation before changing the code.

## 3. Deciding what an edited address means

The agent found that Hoodwin already tracked the selected provider's connection status. The orange text lived inside the ChatGPT card. Moving it into the shared launcher layout would let all four cards use the existing connection state and show the assistant name verified for the current conversation.

The agent raised a question during the design discussion. What should happen if a player successfully tests a Hermes or OpenClaw gateway, then edits its address? Keeping **Signed in** would imply the new address had passed the earlier check.

The engineer settled the rule. An edited address would show **Access not checked** until **Test** started a new check. With that behavior agreed, the engineer explicitly authorized the implementation and the proposed checks.

## 4. Checking the layout and the chat switch

The agent implemented the shared status line and added the missing Preferences hints. In the local x64 Release build, the label for saving chat history was cut off at the minimum Preferences width. The agent adjusted the layout to let it wrap and verified that the full label was readable.

The test for switching Hermes conversations paused the second chat's handshake on purpose. The first chat had shown **Assistant · Fixture Hermes**. During the pause, the old name was already gone and the card read **Connecting**. Once the handshake completed, it showed **Assistant · Nova**. A check of the final name alone could have passed even if the old name stayed on screen until Nova appeared.

| Focused check | Result |
|---|---:|
| Preferences | **124/124** |
| Launcher setup | **393/393** |

The provider checks used local fixtures. The engineer accepted the Preferences and provider status changes at `cedf65b`. A short return message for the work shown here could read as follows.

> Accepted the Preferences hints and provider status changes at `cedf65b`. The focused Preferences and launcher checks passed with local fixtures, and full regression is still due on the version candidate.

The engineer brought that result back to the Version Thread. The coordinator checked the recorded revision and working tree, updated `ROADMAP.md` and prepared the next assignment.[^handoff]

## 5. From completed tasks to version 0.8.0

Once all 13 tasks were complete, the engineer initiated full regression on version candidate `94a305c`. The Windows x64 Release build succeeded, and **2,161 checks passed across 44 groups**.

After the engineer accepted the version, the coordinator updated the shared documentation and opened GitHub pull request #2 for review. Four documentation files, including the changelog, accounted for the difference between the tested candidate and the PR head.

The engineer then authorized the merge into `main` and the release tag. The tag `v0.8.0` points to the merge commit, `a6d2e01`. Publishing release downloads remained a separate decision. [Hoodwin 0.8.0 changelog](../../CHANGELOG.md#080--2026-12-07)

## What task 12 demonstrates

The agent traced the status to its source, proposed a shared implementation and tested what players would see during a chat switch. The engineer decided what Hoodwin should say about an untested address and accepted the change against a specific commit. Full regression gave the engineer separate evidence for accepting the version and authorizing the merge.

[Back to the AAD introduction](README.md) · [Read AAD Revision 1](AAD_Revision_1.md)

[^handoff]: This case shows one way to apply AAD to a real task. At the engineer's direction, tools can automate passing the assignment to the Task Thread and sending the accepted outcome back to the Version Thread. The engineer still selects the task, starts or reuses the Task Thread, authorizes implementation and decides whether to accept the result.
