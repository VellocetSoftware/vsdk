create schema central_private;
revoke all on schema central_private from public, anon, authenticated, service_role;

create role central_runtime noinherit nologin;
grant usage on schema central_private to central_runtime;

create table central_private.central_package_keys (
    key_id uuid not null default gen_random_uuid() unique,
    code_hash bytea primary key check (octet_length(code_hash) = 32),
    package_id text not null check (package_id ~ '^[a-z][a-z0-9-]{0,47}$'),
    issued_by uuid not null,
    issued_at timestamptz not null default now(),
    expires_at timestamptz not null default (now() + interval '30 days'),
    redeemed_by uuid,
    redeemed_at timestamptz,
    revoked_by uuid,
    revoked_at timestamptz,
    check (expires_at > issued_at),
    check ((redeemed_by is null) = (redeemed_at is null)),
    check ((revoked_by is null) = (revoked_at is null))
);

create index central_package_keys_account_idx
    on central_private.central_package_keys (redeemed_by, package_id)
    where redeemed_by is not null and revoked_at is null;

create index central_package_keys_issued_idx
    on central_private.central_package_keys (issued_at desc, key_id desc);

alter table central_private.central_package_keys enable row level security;
revoke all on central_private.central_package_keys from public, anon, authenticated, service_role;
grant select on central_private.central_package_keys to central_runtime;
grant insert (code_hash, package_id, issued_by) on central_private.central_package_keys to central_runtime;
grant update (redeemed_by, redeemed_at, revoked_by, revoked_at) on central_private.central_package_keys to central_runtime;

create policy central_package_keys_runtime on central_private.central_package_keys
    to central_runtime using (true) with check (true);
