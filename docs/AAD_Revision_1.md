# AI-Associated Development (AAD)

*Production Software Development Methodology*

**Revision 1**

## 1. Purpose and Scope

AI-Associated Development (AAD) is a human-directed software production methodology in which AI agents participate in engineering investigation, technical design, implementation, and verification within explicitly defined responsibilities.

AAD governs the organization of work across a product version and its implementation tasks. It is independent of programming language, AI provider, model, IDE, issue tracker, version-control system, and repository hosting service.

The process responsibilities and authorization boundaries defined by AAD take precedence over project-specific instructions, which must conform to them and may impose additional operational limits for safety, security, technical conventions, verification, data access, and tool usage. A **recorded revision** is an identifiable, reproducible project state; a **version development line** is an isolated sequence of such states for one target version. Their implementation and naming are defined by the project.

## 2. Core Principles

### 2.1 Human-directed orchestration

The human engineer directs the development process: product objectives, priorities, agent selection, thread creation, task assignment, implementation authorization, acceptance, and release decisions.

Agents exercise independent engineering judgment within their authorized scope. Human direction determines authority and acceptance; it does not require agents to agree with the human engineer's assumptions or decisions. Agents do not independently create implementation threads, reassign work, expand task boundaries, or advance the production lifecycle without human direction.

### 2.2 Separation of strategic and technical context

A **thread** is a dedicated working conversation between the human engineer and an AI agent.

**Version Threads** hold the strategic context of a release: intended behavior, high-level architecture, task scope, ordering, status, and integration readiness.

**Task Threads** hold the technical context of execution: repository investigation, implementation alternatives, detailed design, code changes, focused tests, and correction cycles.

High-level architecture establishes the responsibilities, relationships, and intended behavior of product components. The human engineer directs and approves this architectural direction without being responsible for designing its code-level implementation. A Version Thread may identify required components and their intended roles at this level, but does not prescribe detailed implementation structures.

The Task Thread agent is responsible by default for developing the technical architecture and detailed design required to achieve the agreed outcome. It presents the proposed design in a clear, human-readable form before implementation is authorized, so the human can evaluate its rationale, significant trade-offs, and risks without having to design or review individual code elements. The human may explicitly choose to direct particular implementation details; otherwise those decisions remain the agent's engineering responsibility.

### 2.3 Progressive technical elaboration

Work is specified at the level of detail appropriate to its stage. Version planning establishes **what** outcome is required and the criteria for accepting it. Task investigation and discussion establish **how** to implement it, using evidence from the current codebase.

A task's scope is defined by its agreed outcome, acceptance criteria, and applicable product and operational constraints, **not by a predefined set of files, modules, or subsystems**. A Task Thread may modify multiple subsystems, including ones not initially anticipated, when necessary to deliver the authorized result. The technical design is not assumed complete when a task is assigned; assumptions and proposed directions remain open to challenge as new evidence becomes available.

### 2.4 Explicit authorization boundaries

Discussion and planning are not implementation authorization. Each implementation task requires explicit human authorization before the agent changes implementation artifacts, including source code, tests, or configuration. Authorization covers the agreed task outcome and overall technical approach, the artifact changes needed across any relevant subsystems, focused checks, and necessary corrections and refinement. It is **not** granted separately for each file, subsystem, or code-level decision.

Within that authorization, the agent independently determines and refines routine implementation details. Discussing or accepting an implementation detail does not automatically make it a binding constraint. The human engineer may explicitly designate architectural, interface, behavioral, or other technical requirements as binding. Revising an explicitly binding requirement, materially departing from the agreed technical approach, or materially changing the agreed task outcome, acceptance criteria, accepted product behavior, or risk exposure requires a new human decision.

Completing investigation or agreeing on a technical proposal does not by itself authorize implementation. Completing an authorized task does not authorize starting the next task. Authorization never removes the agent's responsibility to raise subsequently discovered flaws or material risks.

### 2.5 Sequential, integrated development

Implementation tasks are executed **sequentially**, not in parallel. Each task starts from the accepted, recorded state left by the previous task, within the same version development line.

This preserves a coherent working state, predictable integration, and a traceable sequence of product changes. Multiple small, related tasks may share one Task Thread, but their task boundaries and completion sequence remain distinct.

### 2.6 Evidence-based verification

Agent confidence is not evidence of correctness. Results are evaluated through relevant checks, observable behavior, and explicitly identified limitations.

Focused task verification and full-version regression serve different purposes and have different owners. Test evidence must distinguish synthetic or fixture-based checks, observed live behavior, and human acceptance.

### 2.7 Documentation locality and consolidation

Development documentation follows the scope of the work it describes. Each Version Thread maintains a **version-local documentation scope** for its objectives, task pool, task status, accepted decisions, research outcomes, and other records needed to coordinate that version.

Version-local records may be maintained in repository Markdown files, an issue tracker, a documentation platform, or other connected tools. Their logical ownership and accessibility matter; no particular storage system or integration is required.

Shared project documentation describes accepted product behavior and architecture rather than reproducing the detailed history of a sprint. Following version acceptance, the Version Thread consolidates the version-local records into a structured global changelog entry documenting the product changes delivered in that version, and updates shared product, infrastructure, testing, and architecture documentation wherever the accepted changes affect them.

Documentation is a durable project record, not merely conversation history. Discrepancies between documentation and implementation are investigated and recorded rather than silently resolved. Specifications should have clear ownership and should not be duplicated unnecessarily.

### 2.8 Independent engineering judgment and constructive dissent

AI agents are responsible for exercising independent technical judgment, not merely executing or endorsing human proposals. In both Version Threads and Task Threads, an agent **must clearly raise material concerns** when it identifies a flawed assumption, an unsound decision, an overlooked constraint, a significant risk, or a demonstrably better alternative within its scope. This obligation applies even when the proposal originates from the human engineer or has previously been accepted.

A challenge must be direct, respectful, and technically substantiated. The agent should identify the specific concern, explain its likely consequences, distinguish observed evidence from inference or uncertainty, and recommend a practical alternative or investigation when possible. It must not manufacture objections, present speculation as fact, or agree merely to avoid disagreement.

Constructive dissent is part of engineering collaboration, **not an authorization to act**. The human engineer retains final decision-making authority. Once a concern has been considered and a decision made, the agent follows that decision within its authorized scope, records material accepted risks where relevant, and revisits the matter only when new evidence or a material change warrants it.

## 3. Roles and Responsibilities

### 3.1 Human Engineer — Process Owner

The human engineer:

- Defines product direction and selects the target version and its objectives.
- Creates the Version Thread and establishes the version development line, then manually starts and assigns Task Threads.
- Chooses the AI model, reasoning capacity, and specialist resources appropriate to each task.
- Discusses and approves high-level architectural direction and task scope, considering reasoned objections and alternatives raised by agents.
- Reviews and discusses agent-proposed technical designs in human-readable form and explicitly authorizes implementation after the relevant trade-offs and material risks have been surfaced. The human is not responsible for drafting code-level designs unless explicitly choosing to do so.
- Accepts research outcomes, scope changes, task transitions, and release readiness.
- Controls full regression acceptance and the final integration and release decisions.

These responsibilities are not automatically delegated to a coordinating agent.

### 3.2 Version Thread — Version Coordinator

One Version Thread governs one target version and its version sprint.

It is responsible for:

- Discussing version objectives, expected user-visible behavior, and high-level architectural direction with the human engineer.
- Critically evaluating proposed goals, requirements, scope, ordering, and high-level architectural direction; raising substantiated objections or alternatives when warranted.
- Maintaining a concise version plan, ordered task pool, status, and task-level acceptance criteria.
- Identifying affected or required subsystems at a high level without designing their implementation details.
- Preparing bounded task descriptions for human-directed execution.
- Recording completed and accepted tasks, research findings, scope revisions, and remaining work.
- Maintaining development records within the version-local documentation scope and consolidating them into shared documentation at version acceptance.
- Preparing version closure and the proposed integration of the accepted version changes.

**Restrictions:**

- The Version Thread does **not** create, edit, repair, or refactor production code.
- It does **not** implement tasks, independently launch Task Threads, or choose their models.
- It does **not** perform code review as part of task acceptance.
- It does **not** launch the full regression suite.
- Its scope is the current version sprint; it is not a permanent cross-version project agent.

The coordinator may inspect project revision history and workspace state and perform authorized documentation and release-coordination operations, including preparation of an integration proposal. These permissions do not authorize modifications to implementation artifacts.

### 3.3 Task Thread — Technical Engineering Session

A Task Thread owns technical investigation and execution of an assigned task, bounded by its agreed outcome and acceptance criteria rather than a particular code area. It may be used for one substantial task or a small sequence of related tasks, handled one at a time.

It is responsible for:

- Reading the relevant current project documents and inspecting the actual implementation.
- Investigating affected components, interfaces, dependencies, constraints, and existing tests.
- Independently developing the technical architecture and detailed design for the assigned task and explaining the proposed solution, important design choices, and trade-offs in human-readable terms before implementation authorization.
- Challenging flawed requirements, design choices, or implementation assumptions with technical arguments and evidence, including those proposed or approved by the human engineer.
- Waiting for explicit human authorization before implementation.
- Implementing the approved solution across whichever subsystems are necessary, while preserving unrelated accepted behavior and respecting the agreed task outcome and authorization boundaries.
- Running focused checks, correcting discovered problems, and adding or updating specialized tests where warranted.
- Recording the completed work as an identifiable revision and reporting its outcome, verification evidence, revision identifier, and remaining limitations.

The Task Thread retains the investigation, design, implementation, and verification discussion in one continuous technical context.

### 3.4 Specialist Engineering and Recovery

The human engineer may assign a more capable or specialized agent to unusually complex tasks, broad refactoring, or unexpected system failures. Such work remains subject to the same scoping, authorization, verification, and task-closure rules.

Named models and reasoning settings are **deployment choices**, not normative roles in this methodology. Their mapping is controlled by the human outside project-level agent instructions.

## 4. Version Sprint Lifecycle

A **version sprint** is the controlled development cycle for one target product version. It is defined by its intended scope and accepted result; it does not require a fixed calendar duration.

### 4.1 Initiation

1. The human selects the target version and establishes its goals.
2. A dedicated Version Thread is opened for that version.
3. A dedicated version development line is established from the project's designated integration baseline.
4. The Version Thread reviews the accepted product state, establishes the version-local documentation scope, and prepares the high-level version plan.
5. The human agrees the initial scope and task order after the Version Thread has had the opportunity to identify significant gaps, risks, and alternatives.

**One target version → one Version Thread → one version development line → one controlled integration.**

### 4.2 High-level planning

The Version Thread maintains the intended outcomes, functional changes and fixes, potentially affected or required subsystems, task results and acceptance conditions, and execution order. Tasks are defined by independently verifiable, acceptable outcomes rather than fixed code-area boundaries.

It may establish required component responsibilities and high-level relationships, but does not design implementation-level structures, interfaces, methods, or algorithms. Those decisions belong to the subsequent Task Thread.

The task pool may evolve when accepted research reveals missing work. The coordinator must identify significant planning risks or inconsistencies, challenge questionable requirements or assumptions with reasons, and propose adjustments when warranted. Such changes are discussed and approved by the human.

### 4.3 Sequential execution and handoff

For each task:

1. The human selects the next task and manually starts or reuses an appropriate Task Thread.
2. The Task Thread submits its verified implementation result or documented research findings, together with supporting evidence, for human review. If work stops before such a result is available, the Task Thread follows Section 5.7, reporting partial work and any proposed disposition for human decision.
3. The human engineer explicitly accepts the result, requests corrections, or approves research closure, cancellation, or deferral under Section 5.7.
4. The human returns the accepted outcome or approved task disposition to the Version Thread.
5. The coordinator verifies the agreed recorded baseline, including the outcome revision where applicable, and checks that the shared workspace has no unrecorded task changes.
6. The coordinator records the human's decision and task disposition, updates the task pool/status, and proposes the next task. If coordinator-maintained records are stored in the development workspace, those updates must themselves be recorded before the next task begins.

The coordinator records acceptance; it does not decide technical acceptance on behalf of the human. It does not repeat the task's technical investigation, inspect the code for acceptance, or independently start the next implementation. It may question an incomplete handoff, inconsistent task status, or unresolved scope issue on process grounds, without turning that challenge into code review.

### 4.4 Version closure

When the agreed scope is complete:

1. The Version Thread reviews the accepted task outcomes, highlights material gaps or unresolved release risks for the human to decide, and identifies the version's release-candidate revision.
2. The human initiates the full regression against that recorded candidate and evaluates the results. Automation may execute tests on the human's behalf under the controls in Section 7.
3. Any required fixes proceed through the normal scoped task workflow. If the release candidate changes, the human determines the necessary revalidation against the new candidate.
4. Following human acceptance of the version, the Version Thread consolidates its version-local development records, updates the global changelog with the version's delivered functionality and relevant fixes or removals, and updates shared product, infrastructure, testing, and architecture documentation wherever affected.
5. The Version Thread prepares the integration proposal for the accepted version changes.
6. The approved version changes are integrated into the project's designated release baseline, and the accepted release revision is marked with its version identifier.
7. The Version Thread is closed. The next version begins with its own thread and version development line.

The closure record identifies both the regression-tested candidate and the final integrated release revision when they differ, and describes any intervening changes. Product-affecting changes require human assessment and any necessary revalidation under Section 7.4; documentation-only changes remain traceable without being mistaken for newly validated product behavior.

Integration, version marking, publication, and distribution follow the project's explicit authorization rules.

## 5. Task Thread Lifecycle

### 5.1 Investigation

The Task Thread begins by establishing the actual current state of the affected code and documentation. It reads the shared project documentation **together with accepted version-local decisions and prior task outcomes relevant to the assignment**, since the shared documents may not yet reflect changes accepted during the active version sprint. It identifies relevant dependencies, existing behavior, known constraints, and test coverage. It does not assume that the initial task description determines the implementation. If investigation exposes incorrect assumptions or a materially flawed task premise, the agent explicitly challenges them before proceeding.

### 5.2 Technical proposal and discussion

The agent develops the proposed technical architecture and implementation approach based on its investigation. Before requesting authorization, it explains the design in human-readable terms, including the intended structure, responsibilities, interactions, significant alternatives, trade-offs, and risks. The explanation must be sufficient for informed human review without requiring the human engineer to author implementation design or examine code element by element.

The human and agent may discuss implementation-level details when useful, and the human may explicitly choose to direct particular details. The agent must explain substantial objections to a proposed approach, including a human-proposed approach, with concrete technical reasoning rather than silent agreement. Discussion continues until the overall approach, expected outcome, and any explicitly binding requirements are agreed.

### 5.3 Implementation authorization

The human explicitly authorizes implementation of the agreed overall approach and task outcome, including any technical requirements identified as binding. Neither assignment of the task nor agreement on the proposal alone constitutes this authorization. The authorization is not restricted to the code areas identified during planning; necessary cross-subsystem changes and ordinary code-level decisions remain within the agent's discretion.

### 5.4 Implementation

The agent may modify any number of subsystems necessary to deliver the authorized task outcome, respecting accepted product behavior and project-specific coding, safety, and repository rules. Discovering an additional affected subsystem does not, by itself, require a new task or authorization. The agent may autonomously refine internal code structure, naming, decomposition, and other implementation details, including details discussed during design, provided it preserves binding requirements and does not materially depart from the agreed technical approach.

If the agent needs to revise an explicitly binding technical requirement, materially change the agreed technical approach, task outcome, acceptance criteria, accepted product behavior, or risk exposure, or encounters a feasibility barrier, it presents the evidence and alternatives and requests a human decision before proceeding with the affected change.

### 5.5 Focused verification and refinement

The agent checks the changed functionality and directly affected modules, updates specialized tests when justified by behavior or regression risk, and inspects the result for missed requirements, bugs, or flawed initial assumptions.

Discovered issues are discussed and corrected within the same Task Thread when they concern the agreed task outcome, even if the fixes touch additional subsystems. Refinement remains subject to the binding-requirement and material-change decision boundaries in Section 5.4. The agent must report evidence of incorrect behavior, unsound assumptions, or material risks even when doing so challenges an earlier human decision. **Implementation → verification → refinement** may repeat until the result meets the agreed task criteria.

The agent does not run the full project regression as a routine task-level or revision-recording action.

### 5.6 Task closure

The agent presents an implementation task for closure only after the relevant verification and necessary corrections, then records the result as an identifiable revision. It provides the revision identifier, concise description of changes, checks performed and their results, and any open limitations, accepted risks, or follow-up needs. It does not conceal material concerns to obtain task closure.

The human engineer reviews the verified task outcome and explicitly accepts it or requests corrections. Only after human acceptance is the task considered closed and its outcome handed back to the Version Thread for process recording. A Task Thread's completion report or recorded revision is not, by itself, human acceptance.

### 5.7 Feasibility barriers, material risks, and incomplete tasks

A Task Thread may encounter a feasibility barrier or substantial product risk during investigation, implementation, or verification. **The need to modify additional files, modules, or subsystems is not a reason to close a task as research.**

Research closure is appropriate when the requested outcome cannot be achieved with currently available methods, or the proposed viable approach presents substantial product risk that the human does not authorize. The agent presents the evidence, consequences, and practical alternatives. The human decides whether to continue with a revised approach, stop, or accept the investigation as the task's research outcome.

The human may defer or cancel a task at any stage for reasons unrelated to technical feasibility. The Task Thread preserves relevant investigation findings and the reason for the decision in the task record.

When work is stopped, the outcome is resolved explicitly:

1. If implementation has begun, the Task Thread reports the partial changes, their verification status, unresolved dependencies, and remaining risks.
2. The human decides whether any independently valid partial changes should be retained **after appropriate verification and explicit human acceptance**, reverted, or isolated outside the active version development line. No unaccepted partial implementation is carried forward as the next task's baseline.
3. When research closure is accepted, the agent documents the findings, constraints, and recommended follow-up. The accepted research is preserved as an identifiable recorded revision; it is not represented as completed implementation.
4. The human returns the approved task disposition and agreed baseline to the Version Thread. The coordinator records the outcome and, when the findings require it, updates the remaining task pool through another planning round.

A task stopped for scheduling or priority reasons is recorded as **deferred** or **cancelled**, not incorrectly labeled as research. In all cases, the next task starts only from an accepted, recorded project state with no unrecorded changes (Section 6.1).

## 6. Repository and Documentation Discipline

### 6.1 Development-line continuity

- All tasks for a given version operate on the **same version development line**, in sequence. Routine task execution does not create parallel implementation lines or workspaces.
- Each completed implementation task produces an identifiable recorded revision. Completed research tasks record their accepted documentation as the task deliverable.
- Before a new task begins, the prior task must be accepted or explicitly resolved as research, deferred, or cancelled. The next task starts from the human-approved recorded baseline, with no unrecorded partial changes in the shared workspace.

### 6.2 Version-local development records

Each Version Thread owns a documentation scope limited to the development of its target version. This scope includes the version goals, high-level plan, ordered task pool, task status, accepted decisions, research findings, acceptance records, and remaining work. These records support ongoing coordination without turning shared product documentation into a task log.

The Version Thread records planning and process acceptance. Task Threads retain detailed technical investigation, implementation decisions, and verification evidence within their assigned task scopes, returning the results necessary for version coordination. Material objections, their resolution, and knowingly accepted risks are recorded at the appropriate scope when they affect future work or product decisions; transient discussion need not be copied into shared documentation. Information should be recorded where it belongs rather than duplicated across documents.

Documentation and task management are **tool-independent**. A project may use local Markdown files, a dedicated issue tracker, a documentation service, or a combination of tools connected through interfaces such as MCP. The required property is that version-local records remain accessible, coherent, and traceable throughout the sprint.

### 6.3 Consolidation into shared documentation

At version closure, **after human acceptance**, the Version Thread consolidates the version-local development records into the project's shared documentation. This is a deliberate synthesis of accepted outcomes, **not** a wholesale copy of task descriptions, discussions, or implementation logs.

1. **Review the version-local record.** Collect the final task statuses, accepted research outcomes, decisions, completed changes, and verification results from the version's documentation scope, regardless of the tools in which they are stored.
2. **Extract lasting project knowledge.** Identify the accepted changes that affect the product's behavior, architecture, infrastructure, or testing practices. Resolve documentation inconsistencies against the accepted implementation and record unresolved discrepancies rather than silently inventing a resolution.
3. **Update the global changelog.** Document the product changes delivered in the version, grouped under applicable categories such as **Added**, **Changed**, **Fixed**, and **Removed**. Cover each meaningful functional change, including multiple features delivered by a single large task. The level of detail and length of the entry are determined by the scope of the release, not by a fixed sentence or item limit. Keep individual entries clear and focused on product behavior rather than task chronology or code-level implementation details.
4. **Update the affected shared documents.** Incorporate the resulting product behavior, architectural decisions, infrastructure changes, and testing requirements into their respective current documents. Leave unaffected documents unchanged. The shared documentation must describe the accepted project state, not the development process that produced it.
5. **Close the local documentation scope.** Preserve the version's working records as a completed, version-specific historical record, either in place or in an archive supported by the project's tools. These records remain available for traceability but no longer serve as active instructions or the authoritative description of the current product.

The next Version Thread starts with the updated shared project documentation and establishes its **own** version-local scope. The consolidation process is independent of whether task tracking and documentation use Markdown files, dedicated services, or tools connected through MCP.

Repository structure, naming conventions, test-project location, and application-specific boundaries are defined in project instructions, not in this methodology.

## 7. Verification and Release Control

### 7.1 Task-level checks

Task agents run only relevant, focused tests and builds for changed functionality and affected modules. New or updated automated tests are added to the project's designated test system when justified. Tests must not force unrelated production changes merely to fit the test harness.

### 7.2 Full regression

Full regression is a **version-level or explicitly human-requested activity**, not a default action of either thread. It is normally run at Version Thread closure; the human may request it earlier when risk or project state warrants it.

The human engineer initiates the full regression, or explicitly authorized automation runs it on the engineer's behalf. The Version Thread may coordinate the verification process and examine its results but does not launch the suite itself. The human engineer decides whether to accept the result.

### 7.3 Scheduled verification

Optional scheduled or event-driven automation may execute the full suite against the **latest recorded revision** of a selected version development line, such as a nightly or morning run. Unrecorded local changes are excluded. The resulting reports provide evidence; automated execution does not itself grant release acceptance or permission to modify code.

**An optional automated integration gate may perform fast build and integration checks against recorded revisions. Its scope, triggering conditions, and whether its use is required are determined by the project.**

### 7.4 Release-candidate integrity

Full-regression evidence is associated with the particular recorded revision tested. If code changes after validation, the prior results do not automatically validate the new candidate. The human determines the required repeat checks before accepting the updated candidate.

Verification reports identify what was actually tested and separate observed outcomes from assumptions or unverified claims. Agents must flag material validation gaps or release risks rather than imply readiness when the available evidence does not support it.

## 8. Operating Boundaries

The following boundaries apply throughout the lifecycle:

1. No autonomous progression from planning to implementation, or from one task to the next.
2. No unauthorized revision of explicitly binding technical requirements or material departure from the agreed technical approach, task outcome, acceptance criteria, accepted product behavior, or risk boundaries. Routine implementation decisions and necessary changes across additional subsystems remain within the authorized task.
3. No parallel execution of implementation tasks within the version workflow.
4. No production-code modification or code-review acceptance by the Version Thread.
5. No routine full-regression runs by Task Threads. Full regression is initiated by the human engineer or by explicitly authorized automation, not launched by the Version Thread.
6. No automatic promotion of test execution into human acceptance.
7. No substitution of model-specific orchestration settings for the human's explicit process control.
8. No requirement for an agent to endorse an unsound human proposal; reasoned technical dissent is expected, but it does not override human authorization or scope boundaries.

Project-specific contributor instructions may impose additional operational limits, including data access, external communication, credentials, destructive operations, publication, and testing environments.
