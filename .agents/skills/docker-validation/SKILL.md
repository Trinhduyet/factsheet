---
name: docker-validation
description: Build and verify Factsheet's Docker Compose deployment, health endpoint, and persistent company volume.
---

# Docker validation

From the repository root:

1. Validate Compose and build the image: `docker compose config --quiet` then `docker compose build`. Use a separate project name for smoke workspaces and their volume.
2. Start the app: `docker compose up -d` and check `docker compose ps` until healthy.
3. Verify `GET http://localhost:8080/health` returns success. Provision an account and use the HTTPS management origin according to `docs/MANAGEMENT-AUTH.md`.
4. Create a uniquely named smoke-test company through the authenticated API or UI, publish a demonstration dataset and design, and read the public iframe.
5. Run `docker compose restart`; sign in again and verify the same company, release and public URL.
6. Delete only the smoke-test company through the API, then stop with `docker compose down`. Do not use `docker compose down -v` unless volume deletion is explicitly requested.

Report unavailable Docker daemon, failed image build, unhealthy container, and persistence results separately. Do not describe source/build success as a successful container run.

See `docs/PHASE08-VALIDATION.md` for backup and recovery with the named volume.
