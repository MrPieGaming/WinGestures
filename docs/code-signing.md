# Code signing (Authenticode)

WinGestures ships as a single `.exe` from GitHub Releases. Without an Authenticode signature, Windows SmartScreen treats it as an unknown publisher and shows **"Windows protected your PC"**.

## What CI does

After a Release build, `.github/workflows/build.yml` can sign `WinGestures.exe` with [Azure Artifact Signing](https://learn.microsoft.com/azure/trusted-signing/) (formerly Trusted Signing), then timestamp and verify the signature **before** the SHA-256 checksum and release upload.

Signing is **off until you enable it**. Builds stay unsigned and behave exactly as today until the Azure account, certificate profile, and GitHub settings below exist.

## Enable signing (owner checklist)

### 1. Azure Artifact Signing account (~US$9.99/month)

Individuals: **USA or Canada only**. Orgs: USA, Canada, EU, UK. See [Microsoft's code-signing options](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options).

1. Create or use an Azure subscription.
2. Create an **Artifact Signing** (Trusted Signing) account and a **Public Trust** certificate profile. Complete Microsoft's identity validation (a few business days).
3. Note the account name, certificate profile name, and regional **endpoint** (for example `https://eus.codesigning.azure.net/`).

### 2. App registration for GitHub Actions (OIDC, preferred)

Prefer federated credentials so there is **no long-lived client secret**:

1. Entra ID → App registrations → New registration (e.g. `WinGestures-GitHubActions`).
2. Copy **Application (client) ID** and **Directory (tenant) ID**.
3. Under **Certificates & secrets** → **Federated credentials**, add a credential for this GitHub repo:
   - Issuer: `https://token.actions.githubusercontent.com`
   - Audience: `api://AzureADTokenExchange`
   - Subject: `repo:MrPieGaming/WinGestures:ref:refs/heads/main` (add more subjects for `refs/tags/v*` if you want tag builds to sign; or use `repo:MrPieGaming/WinGestures:environment:code-signing` and protect an environment).
4. On the Artifact Signing account → Access control (IAM) → assign role **Trusted Signing Certificate Profile Signer** (or Artifact Signing Certificate Profile Signer) to that app.
5. Note the Azure **Subscription ID**.

Client-secret auth also works (`AZURE_CLIENT_SECRET`) but expires and is easier to leak; use OIDC if you can.

### 3. GitHub repository settings

**Secrets** (Settings → Secrets and variables → Actions → Secrets):

| Name | Value |
| --- | --- |
| `AZURE_CLIENT_ID` | App registration application (client) ID |
| `AZURE_TENANT_ID` | Directory (tenant) ID |
| `AZURE_SUBSCRIPTION_ID` | Azure subscription ID |
| `AZURE_CLIENT_SECRET` | Only if not using OIDC |

**Variables** (Settings → Secrets and variables → Actions → Variables):

| Name | Value |
| --- | --- |
| `CODE_SIGNING` | `true` (set this **last**, after secrets and Azure resources work) |
| `TRUSTED_SIGNING_ENDPOINT` | Regional endpoint URL ending in `/` |
| `TRUSTED_SIGNING_ACCOUNT` | Artifact Signing account name |
| `TRUSTED_SIGNING_PROFILE` | Certificate profile name |

### 4. Confirm

1. Push a `feature/**` branch or run the workflow with **workflow_dispatch**, or tag a pre-release.
2. The **Sign WinGestures.exe** and **Verify Authenticode signature** steps must succeed.
3. Download the artifact or release exe and check locally:

```powershell
Get-AuthenticodeSignature .\WinGestures.exe | Format-List *
```

Status must be `Valid`, with your publisher name as Subject.

4. After the next signed `v*` release, update the release notes / README first-run text if they still describe an unsigned exe (the workflow already switches release-note wording when `CODE_SIGNING` is `true`).

## SmartScreen after signing

Signing fixes **unknown publisher**. It does **not** guarantee zero SmartScreen prompts on the first downloads of a new file hash. Microsoft builds reputation over time for a consistent publisher identity. EV certificates no longer skip that step (changed in 2024). Keep signing every release with the same profile so reputation accumulates.

## Alternatives

- **OV/IV certificate** from a CA (DigiCert, Sectigo, SSL.com, …): typically US$150–300/year; private key must live on an HSM or cloud signing service. Use if Azure Artifact Signing is unavailable in your region.
- **SignPath Foundation**: free OV-level signing for qualifying open-source projects.
- **Microsoft Store (MSIX)**: Store re-signs packages (different distribution model; not how WinGestures ships today).

Do **not** commit PFX files, passwords, or client secrets to the repository.
