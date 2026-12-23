# 🛡️ Network Security Toolkit

An educational, open-source cybersecurity project built with **.NET 8/10**, demonstrating core network security principles through three practical modules:

- 🔍 **Port Scanning** — async TCP/UDP scanning with job-based status polling
- 🔐 **Brute-force Demo & Defense** — controlled attack simulation with layered defense mechanisms
- 📊 **Monitoring** — network, application, and security metrics via Prometheus + Grafana

Built as both a portfolio showcase and the foundation for a university thesis (*diplomski rad*).

---

## Overview

This is a web application — an ASP.NET Core Web API with a Blazor Server frontend — with an optional standalone console app for running individual tools independently (e.g. running the brute-force simulator from a separate machine).

The project is intentionally built with architecture first: SOLID principles and design patterns are established early, before functionality is expanded. See [`ROADMAP.md`](./ROADMAP.md) for the full phased development plan.

### Modules

**Port Scanner**
- TCP/UDP scanning with configurable port ranges and timeouts
- Async job pattern (start scan → job ID → poll status), non-blocking
- Results exportable to CSV/JSON (planned)

**Brute-force Demo with Defense**
- ASP.NET Core Identity-based login system
- Controlled `BruteForceSimulator` targeting the app's own test accounts
- Defense pipeline built with Chain of Responsibility: **lockout → rate limiting → captcha**

**Monitoring**
- Three layers: network (ping/latency/packet loss/traceroute), application performance (scan throughput, duration), and security events (login attempts, lockouts)
- Prometheus-compatible `/metrics` endpoint (`prometheus-net`)
- Dashboards-as-code: Grafana dashboard JSON checked into `/monitoring`
- Monitored hosts are populated automatically from scanner results, not a static list

---

## Status

| Phase | Scope | State |
|---|---|---|
| 0 | Setup, CI (build + test) | ✅ Done |
| 1 | Port scanner (TCP/UDP), async job API, guardrails, SQLite persistence | ✅ Done |
| 1+ | Scan result export (CSV/JSON) | 🔜 Planned |
| 2 | Brute-force demo + defense pipeline | 🚧 In progress |
| 3 | Monitoring (Prometheus + Grafana) | ⏳ Not started |
| 4 | Blazor UI | ⏳ Not started |
| 5 | Documentation + polish | ⏳ Not started |

**Implemented so far:** TCP and UDP scanners (Strategy + keyed-DI factory),
`POST /api/scan/tcp|udp` + `GET /api/scan/{id}/status`, request guardrails
(port limit, active-job limit, private-network-only targets), persistent job
store with startup recovery, unit and integration tests.

Phase 2 so far: Identity-based login endpoint with seeded demo accounts, a
Chain of Responsibility defense pipeline with the first concrete defense
(`LockoutHandler`, 423 + `Retry-After`), `BruteForceSimulator` with a
private-network-only guardrail, and a `brute-force` command in `ConsoleApp`
to run it. Rate limiting and captcha are next.

Development history and design decisions: see [`DEVLOG.md`](./DEVLOG.md).  
Task board: [GitHub Project](https://github.com/users/Nero265/projects/2).

---

## Architecture

```
/NetworkSecurityToolkit
  /Core           — UI-agnostic business logic (scanner, brute-force, defenses, monitoring)
  /WebApp         — Blazor Server frontend + Web API (MudBlazor UI)
  /ConsoleApp     — CLI entry point for running Core modules independently
  /Data           — EF Core DbContext
  /Tests          — Unit tests
```

**Core is UI-agnostic** — both `WebApp` and `ConsoleApp` depend on `Core`, never the reverse. This keeps the business logic testable and reusable across entry points.

### Design patterns in use

| Pattern | Where |
|---|---|
| Strategy | Scan types (TCP/UDP), export formats |
| Factory | Scanner instantiation based on configuration |
| Chain of Responsibility | Defense pipeline (lockout → rate limiting → captcha) |
| Observer | Host status change notifications (metrics, logs, alerts) |
| Repository | EF Core data access |
| Template Method | General scan workflow (prepare → execute → process results) |

---

## Tech Stack

| Layer | Technology |
|---|---|
| Runtime | .NET 8 (current target), migrating to .NET 10 (LTS) |
| Web/API | ASP.NET Core Web API |
| CLI | System.CommandLine |
| UI | Blazor Server (real-time via built-in SignalR) |
| UI components | MudBlazor |
| Auth | ASP.NET Core Identity |
| ORM / Database | EF Core + SQLite |
| Tests | xUnit + Moq |
| Monitoring | Prometheus (`prometheus-net`) + Grafana |
| Logging | Serilog |
| CI | GitHub Actions |

---

## Getting Started

### Prerequisites
- .NET 8 SDK or later
- (Optional) A VM or host for scan targets — testing is done against an isolated Kali Linux VM (VirtualBox)

### Build & run

```bash
git clone https://github.com/Nero265/network-security-toolkit.git
cd network-security-toolkit
dotnet build
dotnet run --project WebApp --launch-profile https
```

The API listens on `https://localhost:7049` (and `http://localhost:5104` with the
`http` profile). The SQLite database (`app.db`) is created and migrated
automatically on startup.

In Development, seeded test accounts are created on startup — see
[Configuration & secrets](#configuration--secrets).

### Try it

```bash
# start a TCP scan (private/loopback targets only by default)
curl -k -X POST https://localhost:7049/api/scan/tcp \
  -H "Content-Type: application/json" \
  -d '{"host":"127.0.0.1","startPort":78,"endPort":82}'

# poll status with the returned job ID
curl -k https://localhost:7049/api/scan/<jobId>/status
```

Ready-made requests are also in [`test_api.http`](./test_api.http).

### Brute-force simulation (ConsoleApp)

The `brute-force` command runs `BruteForceSimulator` against the app's own login endpoint. `WebApp` must be running (see [Build & run](#build--run)), and the seeded `demo-weak` account must exist (Development environment, see [Configuration & secrets](#configuration--secrets)).

Sample password files are in `ConsoleApp/samples/`. Paths are relative to the directory you run the command from (here: the repository root):

```bash
dotnet run --project ConsoleApp -- brute-force \
  --url https://localhost:7049/api/auth/login \
  --username demo-weak \
  --passwords ConsoleApp/samples/found.txt \
  --max-attempts 50 \
  --delay-ms 100
```

| Option | Description | Default |
|---|---|---|
| `--url` | Login endpoint (required) | – |
| `--username` | Account to attack (required) | – |
| `--passwords` | Path to a text file, one password per line (required) | – |
| `--max-attempts` | Maximum number of login attempts | 100 |
| `--delay-ms` | Delay between attempts in milliseconds | 100 |

Every line of the password file is used as-is (including leading/trailing spaces); only blank lines are skipped.

The output shows the outcome (`Found`, `Blocked` by a defense, or `Exhausted`), the number of attempts and the elapsed time. Exit code is `0` for all three outcomes, `1` for errors, and `130` when cancelled with Ctrl+C.

| Sample file | Expected outcome against `demo-weak` |
|---|---|
| `found.txt` | `Found` (the correct password is in the list) |
| `exhausted.txt` | `Exhausted` (only wrong passwords, fewer than the lockout threshold) |
| `blocked.txt` | `Blocked` (enough wrong passwords for the lockout to trigger first) |

Notes:
- Lockout state is kept in memory, so restart `WebApp` to reset it between runs.
- The target must resolve to loopback/private addresses only; anything else is rejected before a single request is sent.
- Redirects are not followed, so the URL must match the launch profile (`https://localhost:7049` with `--launch-profile https`, `http://localhost:5104` with `--launch-profile http`).
- For HTTPS, run `dotnet dev-certs https --trust` once so the development certificate is trusted.
- Run `dotnet run --project ConsoleApp -- --help` for the full option list.

### Run tests

```bash
dotnet test --filter "Category!=Integration"
```

Integration tests that need a real target (Kali VM) are excluded in CI and run manually.

---

## Configuration & secrets

Seeded test accounts are created on startup **in the Development environment only**.

- **Weak account** (intentionally weak password, for the demo): configured in
  `appsettings.Development.json` under `Seed:Accounts`.
- **Strong account**: the password is not stored in the repo. Set it with
  [.NET user-secrets](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets):

  ```bash
  cd WebApp
  dotnet user-secrets set "Seed:Accounts:Strong:Password" "<your-strong-password>"
  ```

Never commit real credentials. The accounts exist only for demonstrating and
measuring the brute-force defenses against this application's own login endpoint.

---

## Testing Environment

Development and scan/monitoring testing is done against an isolated **Kali Linux VM** (VirtualBox, Host-only Adapter network) — a safe, self-contained target with no risk to third-party infrastructure.

A secondary validation phase against physical Cisco lab equipment (if available) is planned as a later, optional step.

---

## Roadmap

Development follows a phased plan — see [`ROADMAP.md`](./ROADMAP.md) for details on each phase, from architecture setup through documentation and polish.

---

## Documentation

- [`ROADMAP.md`](./ROADMAP.md) — phased development plan
- `ARCHITECTURE.md` — architecture diagram and SOLID/pattern rationale *(coming in a later phase)*
- `SECURITY.md` — responsible use disclaimer *(coming in a later phase)*
- `CONTRIBUTING.md` — contribution guidelines *(coming soon)*

---

## License

This project is licensed under the [MIT License](./LICENSE).

## Disclaimer

This project includes a controlled brute-force simulation tool intended **only** for use against its own test accounts and endpoints, in isolated test environments. It is not intended for use against systems you do not own or have explicit permission to test.
