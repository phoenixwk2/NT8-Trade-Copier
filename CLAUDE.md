# Project rules

## Branch, pull request, merge

`main` changes only through a pull request that the user merges. GitHub refuses direct pushes, force-pushes and
deletion.

1. Start each change on its own branch from an up-to-date `main`.
2. Commit there as you go. Before handing over, every test passes ([how to run them](docs/development.md#test)).
3. Hand the user the commands to push the branch, open the pull request and merge it. Pushing and merging are theirs to
   do, even though the GitHub CLI on this PC could. CI must pass before the merge; it does not build the add-on, so
   build it locally too.
4. Merge with a merge commit (`gh pr merge --merge --delete-branch`). The change log cites commit IDs, which a squash or
   rebase would replace.

`v*` tags are permanent: once pushed, a tag cannot be moved or deleted. Tag only a commit that is already on `main`.

## The repository is public

Commit no account names, log files or personal paths. `reference/` and `.agents/` stay local.
