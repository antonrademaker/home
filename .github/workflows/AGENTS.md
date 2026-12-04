# GitHub Actions

This repository uses SHA-256 Git objects. Set `GIT_DEFAULT_HASH: sha256` in the
environment of every `actions/checkout` step so a newly initialized checkout
can fetch its commits.
