# Verify scripts

Playwright scripts for checks that unit tests cannot do: the real login, the UI in a browser, traces in the Aspire dashboard. They are not part of the test suite; run them by hand with the AppHost up (`dotnet run --project Aspire.AppHost`). Each script's header lists its environment variables.

Playwright is not a project dependency. Point `PLAYWRIGHT_MODULE` at a cached install (`$env:LOCALAPPDATA\npm-cache\_npx\<hash>\node_modules\playwright\index.mjs`, created by any `npx playwright ...` run). The scripts use the installed Chrome (`CHANNEL=chrome`) by default.

| Script | What it does |
|---|---|
| `bff-login-create-patient.mjs` | Logs in through Identity (OIDC + BFF cookie), optionally creates a patient (`CREATE_PATIENT=1`, the trigger for the cross-context messaging flow), optionally saves the cookie (`STATE_OUT`). |
| `ui-walkthrough.mjs` | Read-only UI walkthrough at desktop and phone width: list, filter, detail, delete confirm, user menu, create errors, leave guard. Needs the cookie (`STATE`). Exit code 1 on a failed check or a console error; screenshots in `OUT_DIR`. |
| `aspire-trace-capture.mjs` | Screenshots the Aspire dashboard's Traces view (needs the dashboard login token). |

Typical run:

```powershell
$env:PLAYWRIGHT_MODULE = "$env:LOCALAPPDATA\npm-cache\_npx\<hash>\node_modules\playwright\index.mjs"
$env:BASE_URL = "https://localhost:7001"; $env:STATE_OUT = "$env:TEMP\ddd-state.json"
node scripts/verify/bff-login-create-patient.mjs
$env:STATE = "$env:TEMP\ddd-state.json"
node scripts/verify/ui-walkthrough.mjs
Remove-Item $env:STATE   # the file is a live session cookie
Remove-Item "$env:TEMP\ddd-ui-walkthrough-*" -Recurse   # once you have looked at the screenshots
```

The state file holds a valid login cookie in plain JSON: delete it after the run. Screenshots default to a new folder per run in `%TEMP%` because they show patient names; delete them when done and don't commit them.
