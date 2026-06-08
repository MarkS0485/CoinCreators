set -u
echo "--- key ---"
ls -l ~/.ssh/github
head -1 ~/.ssh/github
if ssh-keygen -y -P "" -f ~/.ssh/github >/dev/null 2>&1; then
  echo "PASSPHRASE: none"
else
  echo "PASSPHRASE: protected (or invalid)"
fi
echo "--- github auth ---"
timeout 15 ssh -T -o BatchMode=yes -o ConnectTimeout=10 git@github.com 2>&1 | head -4
echo "done"
