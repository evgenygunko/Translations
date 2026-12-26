# Translations repository instructions

This repository contains the ASP.NET Core translation API and parser backend.

## Method organization

When a class has more than one method with the same access modifier, group those methods in a region named `#region Public Methods`, `#region Internal Methods`, or `#region Private Methods` as appropriate. Close each region with `#endregion`. Apply the threshold separately to each access level and keep the regions in SA1202 order.

In test classes, group all tests for the same method under test in one `#region Tests for <MethodName>` block, closed with `#endregion`. For example, put all tests for `DownloadSoundAsync` under `#region Tests for DownloadSoundAsync`. Use these regions in place of a general `Public Methods` region for tests. Keep helper methods in their own access-level groups following the rule above.

## Coding conventions

In method declarations, keep all parameters on the same line as the opening `(` or put each parameter on its own line, starting on the line immediately after `(`. Never group multiple parameters on a continuation line.

Always use named, strongly typed models. Ask the user for permission before using an anonymous type such as `new { ... }`, and wait for explicit approval.

Name unit tests `<MethodUnderTest>_<Condition>_<ExpectedResult>`. Start the condition with `When` or `If`. Use PascalCase for each part and separate the three parts with underscores.

Example: `GetDanishSearchTermsAsync_WhenDanishImagePhrasesFlagEnabled_SendsTheWholeDefinitionOnceWithCallerToken`

## Validation

- Before creating a pull request, run `yarn prettier:fix-changed` from the repository root to format only changed files.
- For backend changes, run `dotnet test` from this repository root.
- For endpoint changes, also review the relevant request samples under `source/TranslatorApp/HttpTests`.
- If validation cannot run because of environment limitations, report that explicitly.

## Git and Azure DevOps pull request workflow

When the user explicitly asks to commit a change and create a pull request:

- Preserve unrelated and pre-existing user changes. Commit only files belonging to the requested change.
- Create a new branch named `codex/<short-kebab-case-description>`. Never commit directly to the default branch.
- Use the repository's configured writable remote, currently `origin`, and target its default branch, currently `master`.
- Run the relevant validation described above before committing.
- Commit the requested change with a concise commit message.
- Push the new branch and establish tracking with `git push -u <remote> <branch>`.
- Create an active, non-draft pull request using the Azure DevOps MCP server's `repo_pull_request_write` operation with action `create`.
- Use `refs/heads/<branch>` as the source and `refs/heads/master` as the target.
- Do not use a browser, Azure CLI, `az repos pr`, or another API client to create the pull request.
- If Azure DevOps MCP is unavailable or rejects the request, stop and report the failure instead of silently using another PR creation method.
- Report the repository, branch, commit SHA, validation results, and Azure DevOps pull request link or ID.

If a change also affects the `CopyWordsDA` repository, create a separate branch, commit, push, and pull request in that repository.
