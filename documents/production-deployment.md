# Production deployment and rollback

NewWords.Api runs on the host `arm` as the systemd unit `new-words-api.service`. Each deployment is a
directory of its own, handled by `deploy/release.sh`:

```
/var/www/NewWords.Api/
  releases/20261227T101200Z-581fd34c0ffe/   UTC time and commit of the deployment
  current -> releases/<active release>      what the unit runs
  logs/                                     application logs of all releases
```

## Deploy

**Actions → Deploy NewWords.Api to production → Run workflow**, branch `master`. A merge never deploys.

The run tests, builds, copies the build with its settings into a new release directory and applies the
[migrations](../migration_scripts/README.md), all while the running version keeps serving. Only then does
it switch `current`, restart the service and wait up to 60 seconds for `/health` to answer 2xx and to
report the deployed commit.

| Failure | Result |
| --- | --- |
| Before the switch (build, settings, copy, migration) | The running version is not touched; the new directory is removed |
| The check after the switch | The previous release is started again, the new directory is removed, the run fails |

Once the switch has begun, the script finishes on the host even if the run is canceled or the connection
is lost: it ends with either the checked new release or the previous one.

Do not run the workflow on a ref from before releases existed: its old version writes over the directory
above and points the unit past `current`.

## Rollback

Use this first when a release has a serious bug. It takes seconds: no build and no migration, the
database stays as it is.

**Actions → Roll back production → Run workflow**, or:

```bash
gh workflow run "Roll back production" --ref master
```

Without input it goes back to the release that was active before the current one. To pick another, pass
its directory name with `-f release=<name>`; an unknown name fails and lists the valid ones. The run waits
for a deployment that is already in progress.

When GitHub is not available, run the same script over SSH from any checkout, with a release name after
`rollback` if needed:

```bash
ssh arm bash -s rollback < deploy/release.sh
```

A rollback runs the same check as a deployment. If it fails, the release that was active is started again
and the run fails. `master` still has the bad commit afterwards: fix it before the next deployment.

## What stays on the host

- The three newest releases that passed their check, plus the active one and the one before it. They hold
  rendered secrets, so only the service user can read them.
- `logs/`, across all releases.
- Settings changed without a deployment: drop-ins in `/etc/systemd/system/new-words-api.service.d/`. They
  apply to every release, also after a rollback. The unit file itself is written by each deployment.

The first deployment with releases removes the files that used to lie directly in
`/var/www/NewWords.Api` after its check passes, and runs them again if it fails. Rollback works from the
second deployment on.

## Schema changes must work with the previous release

The previous release serves while the migrations run, and again after a rollback, which does not undo
them. So:

- Only add: new tables, and new columns that are nullable or have a default.
- Drop or rename a column or table in a later release, once no kept release uses it
  (`ssh arm ls /var/www/NewWords.Api/releases`).

## Check

`GET /health` needs no sign-in. It answers 200 with `{"status":"ok","commit":"<full SHA>"}`, or 503 when
the database does not answer:

```bash
curl -s https://new-words-api.shukebeta.com/health
```

To test the release handling locally, without a host: `bash deploy/tests/release.test.sh`.
