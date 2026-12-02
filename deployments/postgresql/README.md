# PostgreSQL on local K3s (Rancher Desktop)

Single-instance PostgreSQL 17 for **local development** in the Rancher Desktop K3s cluster, reachable from the
Windows host through a NodePort.

> The credentials (`admin` / `admin`) are for the local cluster only. Never use these manifests or credentials in a
> shared or production environment.

## Contents

| File | Resource |
|---|---|
| `00-namespace.yaml` | Namespace `postgresql` |
| `01-secret.yaml` | Secret `postgresql-credentials` (`POSTGRES_USER`, `POSTGRES_PASSWORD`, `POSTGRES_DB`) |
| `02-statefulset.yaml` | StatefulSet `postgresql` (`postgres:17-alpine`, 1 replica, pg_isready probes, 5Gi `local-path` PVC) |
| `03-services.yaml` | Headless Service `postgresql-headless` + NodePort Service `postgresql` (5432 → node port 30432) |

A StatefulSet is used rather than a Deployment because it gives the pod a stable identity and its own
PersistentVolumeClaim (`data-postgresql-0`), so the data survives pod restarts and rescheduling.

Resources: requests 100m CPU / 256Mi memory, limits 1 CPU / 1Gi memory.

## Deploy

```sh
kubectl config current-context          # must print: rancher-desktop
kubectl apply -f deployments/postgresql/
kubectl -n postgresql rollout status statefulset/postgresql --timeout=240s
```

## Verify

```sh
kubectl -n postgresql get pods,pvc,svc   # pod 1/1 Running, PVC Bound, svc NodePort 5432:30432
kubectl -n postgresql logs postgresql-0 --tail=20   # "database system is ready to accept connections"
```

From the Windows host (PowerShell):

```powershell
Test-NetConnection localhost -Port 30432
$env:PGPASSWORD = 'admin'; psql -h localhost -p 30432 -U admin -d admin -c "select version();"
```

## Connection details

pgAdmin (Windows host):

| Parameter | Value |
|---|---|
| Host / Server | `localhost` |
| Port | `30432` |
| Maintenance database | `admin` |
| Username | `admin` |
| Password | `admin` |
| SSL mode | `Prefer` (the server has no TLS configured, so the connection falls back to non-SSL) |

.NET (Npgsql) from the Windows host:

```text
Host=localhost;Port=30432;Database=admin;Username=admin;Password=admin;SSL Mode=Prefer
```

From a pod inside the cluster:

```text
Host=postgresql.postgresql.svc.cluster.local;Port=5432;Database=admin;Username=admin;Password=admin
```

## Cleanup

Remove the workload but keep the data (the PVC is not deleted with the StatefulSet):

```sh
kubectl -n postgresql delete statefulset postgresql
kubectl -n postgresql delete service postgresql postgresql-headless
```

Remove everything **including the data** (the `local-path` volume uses reclaim policy `Delete`, so this is
permanent):

```sh
kubectl delete namespace postgresql
```

Changing the credentials in `01-secret.yaml` after the first start has no effect on an existing data directory: the
PostgreSQL image only applies them during initialisation. Change the password with `ALTER ROLE` instead, or delete
the PVC to re-initialise.
