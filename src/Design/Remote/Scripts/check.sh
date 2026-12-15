# circuitRF: what setting up a host puts in place, beyond info.sh.   sh check.sh
[ $MAC = 1 ] && echo "os macos"
( . /etc/os-release 2>/dev/null; echo "os $ID $ID_LIKE" )
echo "uid $(id -u)"
for g in $(id -nG); do case $g in sudo|wheel|admin) echo "admin $g" ;; esac; done
s=unknown
if command -v systemctl >/dev/null 2>&1; then
  s=inactive
  for u in ssh.service sshd.service ssh.socket sshd.socket; do [ "$(systemctl is-active $u 2>/dev/null)" = active ] && s=active; done
elif [ $MAC = 1 ]; then
  # Remote Login is this service, loaded while it is switched on.
  if launchctl print system/com.openssh.sshd >/dev/null 2>&1; then s=active; else s=inactive; fi
fi
echo "sshd $s"
echo "keys $(grep -cv -e '^[[:space:]]*#' -e '^[[:space:]]*$' "$HOME/.ssh/authorized_keys" 2>/dev/null || true)"
echo "systemd $(command -v systemd-run >/dev/null 2>&1 && echo 1 || echo 0)"
