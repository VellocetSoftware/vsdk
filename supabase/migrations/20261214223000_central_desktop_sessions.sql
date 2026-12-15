-- Pending requests have no account until explicitly approved in the browser.
-- Exchange replaces the temporary proof with a separate desktop token hash.
create table central_private.central_desktop_sessions (
    request_id uuid primary key default gen_random_uuid(),
    secret_hash bytea not null unique check (octet_length(secret_hash) = 32),
    account_id uuid references auth.users(id) on delete cascade,
    connected_at timestamptz,
    expires_at timestamptz not null default (now() + interval '10 minutes'),
    check (connected_at is null or (account_id is not null and expires_at > connected_at))
);

create index central_sessions_expiry on central_private.central_desktop_sessions (expires_at);
create index central_sessions_owner on central_private.central_desktop_sessions (account_id);

alter table central_private.central_desktop_sessions enable row level security;
revoke all on central_private.central_desktop_sessions from public, anon, authenticated, service_role;
grant select, delete, insert (secret_hash), update (account_id, secret_hash, connected_at, expires_at)
    on central_private.central_desktop_sessions to central_runtime;
create policy central_sessions_runtime on central_private.central_desktop_sessions
    to central_runtime using (true) with check (true);
