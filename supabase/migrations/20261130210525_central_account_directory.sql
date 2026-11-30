-- Project only the fields required by the staff directory from the private Auth schema.
create view central_private.central_accounts with (security_barrier = true) as
select id as account_id, email, created_at
from auth.users
where deleted_at is null;

revoke all on central_private.central_accounts from public, anon, authenticated, service_role, central_runtime;
grant select on central_private.central_accounts to central_runtime;
