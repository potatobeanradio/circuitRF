#!/usr/bin/env python3
"""Fails when a commit in BASE..HEAD has an AI assistant (Claude) as its AUTHOR.

Every commit merged into circuitRF is authored by the human responsible for it. Crediting the assistant as a
co-author (a Co-authored-by line) is allowed.

usage: check_pr_authors.py <base-sha> <head-sha>      (run inside the repository)
"""
import re
import subprocess
import sys


def is_assistant(name: str, email: str) -> bool:
    name, email = (name or '').strip().lower(), (email or '').strip().lower()
    if email.endswith('anthropic.com') or 'claude[bot]' in email or 'claude[bot]' in name:
        return True
    if re.search(r'\bclaude\b', name):
        # a bare "Claude", or Claude with a model, product or bot word: not a person who happens to be called Claude
        return name == 'claude' or re.search(r'\b(opus|sonnet|haiku|fable|code|anthropic|bot|ai)\b|claude-', name) is not None
    return False


def main() -> int:
    base, head = sys.argv[1], sys.argv[2]
    log = subprocess.run(['git', 'log', '--format=%H%x00%an%x00%ae%x00%cn%x00%ce%x00%B%x1e', f'{base}..{head}'],
                         check=True, capture_output=True, text=True, encoding='utf-8').stdout
    bad = []
    for rec in filter(None, (r.strip('\n') for r in log.split('\x1e'))):
        sha, an, ae, cn, ce, body = rec.split('\x00', 5)
        subject = body.strip().splitlines()[0] if body.strip() else ''
        if is_assistant(an, ae):
            bad.append((sha, subject, f'author "{an} <{ae}>"'))

    if not bad:
        print('Every commit is authored by a human.')
        return 0
    for sha, subject, who in bad:
        print(f'::error title=AI assistant is the author of {sha[:9]}::{sha[:9]} "{subject}": {who}')
    print(f"""
{len(bad)} commit(s) have an AI assistant as their author. circuitRF merges only commits authored by the person
responsible for them (the assistant may be credited as a co-author), so this pull request cannot be merged until
they are rewritten.

To fix it, on the pull request's branch (a contributor on their own branch, or a maintainer with
"Allow edits by maintainers"), naming the human responsible. Only the author changes: every file, merge, date and
message is kept.

  git fetch origin main
  FILTER_BRANCH_SQUELCH_WARNING=1 git filter-branch -f --env-filter 'case "$GIT_AUTHOR_EMAIL" in *anthropic.com|*claude*) GIT_AUTHOR_NAME="Name"; GIT_AUTHOR_EMAIL="email";; esac' -- $(git merge-base HEAD origin/main)..HEAD
  git push --force-with-lease

If the commits cannot be changed, the pull request is not merged.""")
    return 1


if __name__ == '__main__':
    sys.exit(main())
