# AI-Associated Development (AAD)

Hoodwin uses AAD to build software with AI agents. The human engineer chooses what a release should deliver and decides when the result is ready. The agent brings engineering judgment to each task, from investigating the problem to proposing a design and testing the implementation.

Work happens in two conversations. In the **Version Thread**, the engineer and a coordinating agent agree on the release goals and the criteria for accepting each task. In a **Task Thread**, an agent investigates one assignment and proposes an approach. The engineer can challenge it, refine it or authorize implementation. The agent then makes the change and reports what it verified, including any limitations. The engineer decides whether to accept the result and brings that decision back to the Version Thread.

- [AAD in practice](AAD_Example.md) follows the Preferences and provider status task from its first message through local checks and acceptance, then follows Hoodwin 0.8.0 through regression and merge.
- [AAD Revision 1](AAD_Revision_1.md) — the full methodology, including roles, authorization, verification and release decisions.
