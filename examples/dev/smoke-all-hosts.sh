#!/usr/bin/env bash
# Deterministic end-to-end smoke for every example host, one runtime at a time. Two onboardings per host:
#   flow:  Trigger(StartOnboarding) -> status(keyLive:true) -> raise the onboarding events -> the flow completes
#          (its natural completion shreds the key: status(keyLive:false) with no erase)
#   erase: Trigger(StartOnboarding) -> status(keyLive:true) -> erase -> status(keyLive:false)
# A flow that faults at a step keeps its key, so it fails the first check instead of passing the smoke.
#
# Two backend-timing facts make a naive "start, then erase once" flaky; this driver gates on the
# actual ready/done signals instead of fixed sleeps, so it never flakes:
#   * Zeebe accepts the first CreateProcessInstance only once the broker has settled after the host's
#     startup BPMN deploy, so we RETRY StartOnboarding until it returns a valid instance id.
#   * The subject is indexed only when the first governed step runs on the worker (~1-2s on Temporal),
#     and erase routes by that index, so we RETRY erase until the key actually shreds.
#
# Usage: examples/dev/smoke-all-hosts.sh [Host ...]   (default: all six)   --no-build to skip the build.
set -u
cd "$(dirname "$0")/../.." || exit 1   # repo root (soex-workflow/)

BUILD=1; HOSTS_ARG=()
for a in "$@"; do case "$a" in --no-build) BUILD=0;; *) HOSTS_ARG+=("$a");; esac; done
declare -A PORT=( [InProc]=5101 [Temporal]=5102 [DurableTask]=5103 [Elsa]=5104 [Restate]=5105 [Zeebe]=5106 )
ORDER=("${HOSTS_ARG[@]:-InProc Temporal DurableTask Elsa Restate Zeebe}"); ORDER=(${ORDER[@]})
# The manager exposes one polymorphic operation, Trigger(TriggerBase); the start case is a nested record whose
# full name is the $type discriminator. POST it to /IMembershipManager/Trigger; the reply is the bare instance id.
TYPE='PiiMaker.Manager.Membership.Interface.TriggerBase+StartOnboarding'
T_VERIFIED='PiiMaker.Manager.Membership.Interface.TriggerBase+AccountVerified'
T_ACCEPTED='PiiMaker.Manager.Membership.Interface.TriggerBase+InviteAccepted'

trigger() {  # trigger <port> <type> <email>; prints the reply
  curl -s -m12 -X POST "http://localhost:$1/IMembershipManager/Trigger" -H 'Content-Type: application/json' \
    -d "{\"\$type\":\"$2\",\"orgId\":\"org-1\",\"email\":\"$3\",\"offer\":\"pro\",\"attempt\":0}"
}

start_onboarding() {  # start_onboarding <port> <email>; retries until a valid id (Zeebe broker settle); prints the id
  local id=""
  for i in $(seq 1 20); do
    id=$(trigger "$1" "$TYPE" "$2" | tr -d '"'); [[ "$id" == onboard-* ]] && break; sleep 2
  done
  echo "$id"
}

[ "$BUILD" = 1 ] && { echo "building examples..."; dotnet build examples/SoEx.Workflow.Examples.sln -v q --nologo >/dev/null || { echo "build failed"; exit 1; }; }

pid_on() { ss -ltnp 2>/dev/null | grep ":$1 " | grep -oP 'pid=\K[0-9]+' | head -1; }
kill_orphan_sidecar() { local p; p=$(pid_on 9081); [ -n "${p:-}" ] && { kill "$p" 2>/dev/null; sleep 1; }; }

PASS=0; FAIL=0; RESULTS=()
for H in "${ORDER[@]}"; do
  P=${PORT[$H]:-}; [ -z "$P" ] && { echo "unknown host: $H"; continue; }
  EMAIL="smoke-$H-$RANDOM@example.com"; LOG="${TMPDIR:-/tmp}/piimaker-smoke-$H.log"
  echo "=== $H on :$P ==="
  [ "$H" = "Restate" ] && kill_orphan_sidecar
  (dotnet run --project "examples/PiiMaker/Hosts/$H" --no-build -- "$P" >"$LOG" 2>&1 &)

  # 1) wait for the web endpoint (up to 40s)
  up=0; for i in $(seq 1 20); do curl -sf -m5 "http://localhost:$P/example/host" >/dev/null 2>&1 && { up=1; break; }; sleep 2; done

  # 2) the flow: start, then raise the onboarding events until the flow completes on its own. A raise the flow
  #    is not waiting for is buffered or refused, so both events are sent on each try (up to ~40s).
  FLOW_EMAIL="smoke-flow-$H-$RANDOM@example.com"
  FID=$(start_onboarding "$P" "$FLOW_EMAIL")
  F1=$(curl -s -m8 "http://localhost:$P/example/status/$FID" 2>/dev/null)
  done_flow=""
  if [[ "$FID" == onboard-* ]] && echo "$F1" | grep -q '"keyLive":true'; then
    for i in $(seq 1 20); do
      trigger "$P" "$T_VERIFIED" "$FLOW_EMAIL" >/dev/null 2>&1
      trigger "$P" "$T_ACCEPTED" "$FLOW_EMAIL" >/dev/null 2>&1
      sleep 2; F2=$(curl -s -m8 "http://localhost:$P/example/status/$FID" 2>/dev/null)
      echo "$F2" | grep -q '"keyLive":false' && { done_flow="after $i raise round(s)"; break; }
    done
  fi
  echo "  flow:  id=${FID:-<none>}  start=$F1  ${done_flow:+completed $done_flow}"

  # 3) the erase: start, then retry erase until the key shreds (handles the subject-index lag; up to ~24s)
  ID=$(start_onboarding "$P" "$EMAIL")
  S1=$(curl -s -m8 "http://localhost:$P/example/status/$ID" 2>/dev/null)
  shred=""
  if [[ "$ID" == onboard-* ]]; then
    for i in $(seq 1 12); do
      curl -s -m10 -X POST "http://localhost:$P/example/erase" -H 'Content-Type: application/json' -d "{\"subject\":\"$EMAIL\"}" >/dev/null 2>&1
      sleep 2; S2=$(curl -s -m8 "http://localhost:$P/example/status/$ID" 2>/dev/null)
      echo "$S2" | grep -q '"keyLive":false' && { shred="after $i erase attempt(s)"; break; }
    done
  fi

  echo "  erase: id=${ID:-<none>}  start=$S1"
  if [ -n "$done_flow" ] && [[ "$ID" == onboard-* ]] && echo "$S1" | grep -q '"keyLive":true' && [ -n "$shred" ]; then
    echo "  shredded $shred -> RESULT: PASS"; PASS=$((PASS+1)); RESULTS+=("$H PASS")
  else
    echo "  RESULT: FAIL (web-up=$up, flow=${done_flow:-not completed}, last-status=${S2:-<none>})"; FAIL=$((FAIL+1)); RESULTS+=("$H FAIL"); tail -8 "$LOG" | sed 's/^/  | /'
  fi
  p=$(pid_on "$P"); [ -n "${p:-}" ] && kill "$p" 2>/dev/null
  [ "$H" = "Restate" ] && kill_orphan_sidecar
  sleep 2
done

echo; echo "==================== SMOKE SUMMARY ===================="
for r in "${RESULTS[@]}"; do echo "  $r"; done
echo "  PASS=$PASS FAIL=$FAIL"
[ "$FAIL" = 0 ]
