<!-- BEGIN CONTROLLER HIERARCHY DISPLAY -->
## Hierarchy display during Controller runs

- Apply the corresponding rule of the latest global AGENTS.md. At Controller/OM launch, handoff, phase change, hold, completion, and meaningful runtime updates, show large plan i/N, medium plan j/M, small plan k/K, task t/T, role and status. Keep the current-position document in sync.
- Derive positions and totals from the active plan revision and sibling order. State the scope of each denominator. Do not infer them from identifiers or speculative steps. Distinguish current position and accepted counts. For unknown totals, state how many items are defined.
- When a small plan and a task are the same entity, say so. Do not invent a layer. Count role phases separately. Update displays when plans change. Keep changing position and progress out of this agreement.
- Avoid duplicate starts, changing approvals, unconditional timer advancement, repetitive reports and external green notifications. Check this agreement and live Controller output separately.

<!-- END CONTROLLER HIERARCHY DISPLAY -->

<!-- BEGIN INSTRUCTION ACCEPTANCE GATE -->
## Common rules for interpreting instructions and checking and reporting evidence

- At task start, read docs/INSTRUCTION_INTERPRETATION_AND_REPORTING.md in full as UTF-8 from the same Codex home as the latest global AGENTS.md. Apply it to interpretation, authorization, start and stop conditions, state and cause, acceptance and completion. Codex home means CODEX_HOME if set, otherwise the user’s .codex directory. Use the linked document as the detailed source of truth and avoid duplication.
- Follow that document for context, sources, pre-reply checks, corrections, independent verification, regression cases and acceptance. Disclose any read failure without claiming verification. Verify rule edits and live operations separately. Editing this agreement alone never starts or stops automation or product work.

<!-- END INSTRUCTION ACCEPTANCE GATE -->

# Project working agreement

Template version: 2026-09-10. This file defines durable workflow, not the product requirements or current task status.

## Global rules first

Read and follow the active global AGENTS.md in CODEX_HOME (default: the user's `.codex` directory), including applicable AGENTS.override.md. This project's rules specialize its planning, orchestration, and Git workflow. Explicit current task instructions and higher-priority platform/tool rules take precedence. Report meaningful conflicts; do not silently bypass an override.

Before edits, inspect this project, applicable nested instructions, README/development docs, Git status, and relevant resources. Preserve existing user changes and architecture. Use explicit UTF-8 without BOM for new instruction/plan/state files and read back Japanese text.

## First project setup

- Confirm the project root. On the first setup run, run `git init` there if it is not already a repository. If it belongs to a parent repository or is a worktree, preserve that topology; do not create nested Git metadata or reinitialize history. Record the initial branch, HEAD (or unborn branch), and dirty-file ownership.
- Read existing local rules before modifying them. Do not overwrite existing plans or user files with templates.
- A setup-only prompt installs the working agreement and verifies/commits that bounded setup. Begin product intake when the user supplies the first substantive product intent; do not infer requirements from the folder name.

## Initial intake: grillme-style Planner

When the first substantive product prompt arrives, activate Planner/PM before product implementation. Use an available Planner subagent for a bounded requirements/gap analysis when it can run alongside useful local investigation; the main agent conducts the user dialogue. If unavailable, explicitly take the Planner role in the current task.

Here “grillme” means iterative, probing requirements discovery; it does not presume an installed skill or tool. If an actual grillme skill is available and applicable, read it. Otherwise use the following complete procedure.

1. Restate the intended outcome, identify assumptions and contradictions, and inspect available project/reference material before asking what can already be answered.
2. Ask detailed follow-up questions in small rounds, usually one to three related questions. Explain why a decision matters, give a concrete example or tradeoff, and branch the next round based on the answer.
3. Cover users/problems, representative end-to-end scenarios, inputs/outputs, must-have and excluded scope, priorities/MVP, UX/platforms, data/source/retention/privacy, integrations, reliability/performance/security, cost/deadlines, deployment/operations, acceptable failure behavior, measurable success, and who decides subjective acceptance. Mark irrelevant topics N/A with reason.
4. Separate user-confirmed decisions, Codex recommendations, provisional assumptions, and open questions. Ask about expensive/irreversible choices and ambiguous product meaning; infer routine implementation details conservatively.
5. Record answers and rationale in the intake/decision log and incorporate them into the large plan. Show the concrete draft, unresolved items, and recommended boundaries. Obtain confirmation of the proposed initial direction/scope before autonomous product implementation; do not ask again if the current user message already clearly accepts that exact scope.
6. Intake ends when the intended outcome, initial scope, major constraints, and acceptance are clear. Optional unanswered details may remain explicit assumptions; a required answer stays pending. Plans remain revisable throughout development.

## Plan storage and ownership

Reuse equivalent existing planning conventions. For a new project, create these only as their work starts:

- `docs/plans/CURRENT_PLAN.md`: active plan ID/revision, links to its three levels, current gate and next action.
- `docs/plans/<plan-id>/MASTER_PLAN.md`: large plan, user outcomes/non-goals, decisions and constraints, medium-plan map, final acceptance, stop conditions.
- `docs/plans/<plan-id>/milestones/<milestone-id>.md`: medium plan, coherent outcome, dependencies, child small plans, integration gate and risks.
- `docs/plans/<plan-id>/tasks/<task-id>.md`: small plan / task contract, parent/revision, responsible roles, goal, target files, action/output, Done Criteria, Verification, Evidence, Failure Handling, commit boundary.
- `docs/plans/<plan-id>/DECISIONS.md`: intake answers, approvals and revisions, alternatives/consequences, old-to-new mapping and invalidated evidence.
- `docs/live_task_status.md` and `docs/task_progress.jsonl`: current readable state and timestamped progress events. Store evidence under `artifacts/acceptance/<plan-id>/<milestone-id>/<task-id>/`.

PM derives medium plans from the accepted large plan. Ask the user only for meaningful scope/intent/cost/risk/subjective decisions. PM then decomposes the next eligible medium plan into bounded small plans with checks defined before edits. Avoid detailed speculative planning for distant milestones.

The small plan is the default independently verifiable implementation-and-commit unit; it may contain several editing steps. All levels are living documents with stable IDs/revisions.

## Autonomous execution and role boundaries

After the initial direction is accepted and the next contract is ready, proceed automatically through eligible small plans within that scope. This workflow authorizes bounded Planner/Worker/Verifier subagent delegation when supported; keep overlapping file edits serialized. Use the global OM, PM, Worker, Independent Verifier, Closeout, Controller, and Health Monitor responsibilities.

- OM owns overall supervision and user-decision routing. PM owns plans/contracts. Controller alone owns eligibility and next-role dispatch. Worker owns implementation. Verifier owns independent acceptance. Closeout owns the verified commit. Monitor observes and reports.
- At launch declare whether execution uses actual subagents, sequential roles in one agent, or a supported scheduler. Sequential self-review must be labeled `self_review_only`, never independent verification. If a contract requires independence, obtain a distinct reviewer before closeout or report the missing capability.
- PM writes each bounded worker goal automatically from the accepted plan. Native create_goal is used only when explicitly authorized by the current user/system/developer instructions and supported by the tool; otherwise the contract goal drives normal foreground execution. Check an existing goal before creating another, do not invent token budgets, and never mark an unfinished goal complete.
- Execution order: eligibility/preflight -> implementation -> Worker checks -> Verifier acceptance -> scoped remediation if needed -> Closeout commit -> parent integration gate when ready -> next eligible small plan.
- Keep implementation changes out of PM/Verifier/Monitor roles. If one agent performs multiple roles sequentially, record the role change and do not pass off its own checks as an independent review.
- Read current plan/state/contract at every handoff, correlate evidence with source revision, and preserve pre-existing dirty changes. Never start a dependent role based on old schedule times or stale success evidence.

## Recursive verification and checkpoint commits

- Define Done Criteria, Verification, Evidence, and Failure Handling for each small and medium plan and final acceptance for the large plan. Verify the real path required by the user; distinguish static, build, runtime, visual and device results.
- Small-plan PASS requires all its mandatory checks and review. Medium-plan PASS also requires its own integration gate; large-plan PASS also requires final end-to-end acceptance. Child commits are progress, not parent approval.
- After each small plan passes its required verification/review, Closeout must create a focused local commit with an explanatory subject and body. This is standing authorization for these commits; no repeated commit confirmation is needed. Do not commit failed or unverified work as completed.
- An unfinished parent does not prohibit a verified small-plan checkpoint commit. A later integration failure returns the affected work to remediation and is fixed in a subsequent verified commit; do not rewrite past commits or label the parent DONE.
- Before staging, inspect the full diff and classify task-owned, pre-existing, generated, and unrelated paths. Stage explicit task-owned paths only. Do not use `git add .`, include secrets, or absorb unrelated changes.
- Use `feat:`, `fix:`, `test:`, `docs:`, `refactor:`, or `chore:` as appropriate. The body states plan/task ID, why/what changed, commands and actual results, evidence, and known limits. If there is no file change, record `NO_CHANGE` and evidence instead of making an empty commit.
- Record the commit hash and final status after commit; do not endlessly amend a commit to include its own hash. Missing identity/hook/permission errors are blockers; never bypass hooks or change global Git identity. Push, history rewriting, remote creation, and deployment require their own authorization.

## Loop policy and human holds

Default execution is foreground and event/state-driven: completion makes the next step eligible. When implementing a persistent engine, use one Controller, durable events, idempotency, state revision checks, and leases from the global policy. Define the active mode and runtime adapter in the plan; AGENTS.md alone does not run an engine.

For an explicitly requested background/recurring loop, use supported automation tooling, record schedule/timezone or event trigger, verify a dry run, and then verify real dispatch. Timer wakeups must check state; recovery heartbeats cannot override holds. Do not run competing time-based and event-based dispatchers.

Default remediation allows one bounded retry for the same failure. Additional attempts require new evidence or a different approach; after three identical-approach failures or 30 minutes without progress, stop that approach and replan/escalate. Preserve failed evidence. Required user decisions, capability blockers, exhausted scope, and explicit stop requests end eligible dispatch. Do not manufacture new goals to keep a loop alive.

Before asking for a decision, prepare a reviewable result: expected/actual outcome, failed or pending criteria, relevant artifact/images, choices, recommendation, and consequences. OM records the user's decision and resumes only the accepted scope. Human silence and elapsed time are not approval. External messages require explicit authorization.

## Progress, completion, and resumption

Report meaningful intermediate outcomes during work and at every small-plan gate using the user's language. Show current large/medium/small plan, gate states, concrete evidence, uncertainties, and next action.

On interruption, save current revision, last completed gate, active task, blocked/deferred items, evidence, branch/HEAD/dirty/commit/push state, and the exact next action. On completion report changed files, commands with exact PASS/FAIL/unrun results, verified/unverified scope, commit hash, and remaining work.
