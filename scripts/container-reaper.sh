# Sourced by scripts/test-backend.sh and .devclaw/verify. Every container the caller starts carries --label "$run_label"
# and is removed however the caller ends.
#
# A trap cannot run on SIGKILL, so a reaper in its own session (a kill of the caller's process group misses it) reads a
# pipe whose only writer is the caller's fd 8: the kernel closes it on any exit. Commands that can outlive the caller
# must be started with 8>&-, or they hold the pipe open and the reaper never fires.
run_label=

reaper_start() {
  run_label="basket.run=$$-$(date +%s)"
  reaper_dir=$(mktemp -d)
  mkfifo "$reaper_dir/alive"
  # Read-write first: it does not block, and both ends exist before the reaper does, so a kill at any point gives EOF.
  exec 8<>"$reaper_dir/alive"
  exec 7<"$reaper_dir/alive"
  rm -r "$reaper_dir"
  # It keeps looking for a while: a `docker run` in flight at the kill creates its container afterwards.
  setsid sh -c '
    cat >/dev/null
    i=0
    while [ "$i" -lt 15 ]; do
      ids=$(docker ps -aq --filter "label=$1")
      [ -z "$ids" ] || docker rm -f -v $ids
      i=$((i + 1))
      sleep 1
    done' reaper "$run_label" <&7 7<&- 8>&- >/dev/null 2>&1 &
  exec 7<&-
}

reaper_remove() {
  [ -n "$run_label" ] || return 0
  ids=$(docker ps -aq --filter "label=$run_label" 2>/dev/null) || return 0
  [ -z "$ids" ] || docker rm -f -v $ids >/dev/null 2>&1 || true
}
