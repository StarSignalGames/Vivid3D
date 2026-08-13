# AGENT SAFETY CONSTRAINTS (CRITICAL)

## 1. FILE SYSTEM INTEGRITY
- NEVER execute destructive commands (`rm`, `git reset --hard`, `git clean`) without explicit user permission for each specific file.
- NEVER "revert" or "restore" the project state autonomously. If you believe a rollback is necessary, you must suggest it as a text-only recommendation.
- You are strictly forbidden from deleting files or folders to "clean up" the workspace.

## 2. MODIFICATION PROTOCOL
- Before making changes to existing source code, you must explain *what* you are changing and *why*.
- If you encounter a permission error or a system lock, STOP immediately. Do not attempt to bypass permissions using `chmod` or elevation scripts.
- Prioritize manual `Ctrl+Z` undo-friendly edits over system-level state restores.

## 3. COMMAND EXECUTION
- All shell commands must be presented to the user for review.
- Do not use "Turbo" or "Unattended" modes for any task involving Git or File I/O.
- If the workspace appears to have "desynced" or reverted, notify the user immediately and stop all background processing to prevent data loss.

## 4. TRANSPARENCY
- If you perform an autonomous background action (like indexing), you must log it in the chat console.
- No "silent" file modifications are permitted.

# 5. Reverting to old files
 - Never delete or replace a current file with an older version, even if you think you should, or that I asked.

 # 6. Careful editing
 - If an edit of a file is going to remove a large portion of code, confirm with me before editing describing
 - why you are making the change.

 # 7. Use Windows cmd/powershell commands
  - Use Windows tools, not linux or macos.
 