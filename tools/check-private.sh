#!/bin/sh
# Fails when a file that git would publish holds one of your private terms: hosts, names, identifiers.
# The terms are in .private-terms, one per line, which is ignored by git because the list is private too.
# Runs before every commit once you have set: git config core.hooksPath tools/git-hooks
set -eu
cd "$(git rev-parse --show-toplevel)"
if [ ! -s .private-terms ]; then
  echo "check-private: no .private-terms here, nothing to check" >&2
  exit 0
fi
# The table of countries is public and has every name in it, so it would only raise false alarms.
if git ls-files -z --cached --others --exclude-standard -- ':!server/src/Planetime.Server/Reference/Data/countries.tsv' |
  xargs -0 grep -IniFf .private-terms -- /dev/null; then
  echo "check-private: the lines above hold private terms" >&2
  exit 1
fi
