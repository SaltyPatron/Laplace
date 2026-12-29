using System.Collections.Frozen;

namespace Laplace.Engine.Core;

public sealed record NativeSqlQuery(string Name, string Text, string[] ParameterTypes);

public static class SqlCatalog
{
    private static readonly FrozenDictionary<string, NativeSqlQuery> Queries = new Dictionary<string, NativeSqlQuery>(StringComparer.Ordinal)
    {
        ["access.admin_count"] = new("access.admin_count", "SELECT count(*) FROM app.platform_roles WHERE role='administrator'", []),
        ["access.delete_role"] = new("access.delete_role", "DELETE FROM app.platform_roles WHERE user_id=$1", ["uuid"]),
        ["access.events"] = new("access.events", "SELECT e.event_id,e.user_id,e.actor,e.previous_role,e.role,e.occurred_at,coalesce(person.email,person.display_name),coalesce(actor.email,actor.display_name) FROM app.platform_role_events e LEFT JOIN app.users person ON person.user_id=e.user_id LEFT JOIN app.users actor ON actor.user_id = CASE WHEN e.actor ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' THEN e.actor::uuid END ORDER BY e.event_id DESC LIMIT 50", []),
        ["access.has_role_events"] = new("access.has_role_events", "SELECT EXISTS(SELECT 1 FROM app.platform_role_events WHERE user_id=$1)", ["uuid"]),
        ["access.insert_role_event"] = new("access.insert_role_event", "INSERT INTO app.platform_role_events(user_id,actor,previous_role,role) VALUES($1,$2,$3,$4)", ["uuid", "text", "text", "text"]),
        ["access.lock_roles"] = new("access.lock_roles", "LOCK TABLE app.platform_roles IN SHARE ROW EXCLUSIVE MODE", []),
        ["access.people"] = new("access.people", "SELECT u.user_id,u.display_name,u.email,r.role,ARRAY(SELECT DISTINCT e.provider FROM app.external_identities e WHERE e.user_id=u.user_id ORDER BY e.provider) FROM app.users u LEFT JOIN app.platform_roles r USING(user_id) WHERE $1='' OR strpos(lower(coalesce(u.display_name,'')||' '||coalesce(u.email,'')||' '||u.user_id::text),lower($1))>0 ORDER BY r.role IS NULL,u.display_name NULLS LAST,u.user_id LIMIT 100", ["text"]),
        ["access.stored_role"] = new("access.stored_role", "SELECT role FROM app.platform_roles WHERE user_id=$1", ["uuid"]),
        ["access.upsert_role"] = new("access.upsert_role", "INSERT INTO app.platform_roles(user_id,role,updated_at) VALUES($1,$2,now()) ON CONFLICT(user_id) DO UPDATE SET role=EXCLUDED.role,updated_at=now()", ["uuid", "text"]),
        ["access.user_exists"] = new("access.user_exists", "SELECT 1 FROM app.users WHERE user_id=$1", ["uuid"]),
        ["access.workspaces"] = new("access.workspaces", "SELECT t.tenant_id,t.display_name,t.kind,count(m.user_id) AS members FROM app.tenants t LEFT JOIN app.tenant_memberships m USING(tenant_id) GROUP BY t.tenant_id ORDER BY t.display_name,t.tenant_id LIMIT 200", []),
        ["account.accept_invitation"] = new("account.accept_invitation", "WITH membership AS (INSERT INTO app.tenant_memberships(tenant_id,user_id,role) VALUES($1,$2,$3) ON CONFLICT(tenant_id,user_id) DO NOTHING RETURNING user_id) UPDATE app.workspace_invitations SET accepted_at=now(),accepted_by=$2 WHERE invitation_id=$4 AND tenant_id=$1", ["text", "uuid", "text", "uuid"]),
        ["account.create_invitation"] = new("account.create_invitation", "INSERT INTO app.workspace_invitations(invitation_id,tenant_id,token_hash,role,created_by,expires_at) SELECT $1,$2,$3,$4,$5,$6 WHERE EXISTS(SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$2 AND user_id=$5 AND (role='owner' OR (role='admin' AND $4='member')))", ["uuid", "text", "bytea", "text", "uuid", "timestamptz"]),
        ["account.create_workspace"] = new("account.create_workspace", "WITH workspace AS (INSERT INTO app.tenants(tenant_id,display_name,kind) VALUES($1,$2,'organization') RETURNING tenant_id) INSERT INTO app.tenant_memberships(tenant_id,user_id,role) SELECT tenant_id,$3,'owner' FROM workspace", ["text", "text", "uuid"]),
        ["account.invitations"] = new("account.invitations", "SELECT invitation_id,role,created_at,expires_at FROM app.workspace_invitations WHERE tenant_id=$1 AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at>now() ORDER BY created_at DESC,invitation_id", ["text"]),
        ["account.lock_invitation"] = new("account.lock_invitation", "SELECT i.invitation_id,i.tenant_id,i.role FROM app.workspace_invitations i JOIN app.tenant_memberships m ON m.tenant_id=i.tenant_id AND m.user_id=i.created_by WHERE i.token_hash=$1 AND i.expires_at>now() AND i.revoked_at IS NULL AND i.accepted_at IS NULL AND (m.role='owner' OR (m.role='admin' AND i.role='member')) FOR UPDATE OF i", ["bytea"]),
        ["account.lock_workspace"] = new("account.lock_workspace", "SELECT tenant_id FROM app.tenants WHERE tenant_id=$1 FOR UPDATE", ["text"]),
        ["account.members"] = new("account.members", "SELECT u.user_id,u.display_name,u.email,m.role FROM app.tenant_memberships m JOIN app.users u USING(user_id) WHERE m.tenant_id=$1 ORDER BY m.created_at,u.user_id", ["text"]),
        ["account.membership_role"] = new("account.membership_role", "SELECT role FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2", ["text", "uuid"]),
        ["account.preview_invitation"] = new("account.preview_invitation", "SELECT t.display_name, i.role, i.expires_at, coalesce(u.display_name, u.email, 'Workspace administrator'), m.role FROM app.workspace_invitations i JOIN app.tenants t ON t.tenant_id = i.tenant_id JOIN app.users u ON u.user_id = i.created_by JOIN app.tenant_memberships inviter ON inviter.tenant_id = i.tenant_id AND inviter.user_id = i.created_by LEFT JOIN app.tenant_memberships m ON m.tenant_id = i.tenant_id AND m.user_id = $2 WHERE i.token_hash = $1 AND i.revoked_at IS NULL AND i.accepted_at IS NULL AND i.expires_at > now() AND (inviter.role = 'owner' OR (inviter.role = 'admin' AND i.role = 'member'))", ["bytea", "uuid"]),
        ["account.remove_member"] = new("account.remove_member", "DELETE FROM app.tenant_memberships target WHERE target.tenant_id=$1 AND target.user_id=$2 AND EXISTS(SELECT 1 FROM app.tenant_memberships actor WHERE actor.tenant_id=$1 AND actor.user_id=$3 AND (actor.role='owner' OR (actor.role='admin' AND target.role='member'))) AND (target.role<>'owner' OR (SELECT count(*) FROM app.tenant_memberships WHERE tenant_id=$1 AND role='owner')>1)", ["text", "uuid", "uuid"]),
        ["account.rename_workspace"] = new("account.rename_workspace", "UPDATE app.tenants SET display_name=$3,updated_at=now() WHERE tenant_id=$1 AND EXISTS(SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2 AND role IN('owner','admin'))", ["text", "uuid", "text"]),
        ["account.revoke_invitation"] = new("account.revoke_invitation", "UPDATE app.workspace_invitations SET revoked_at=now() WHERE invitation_id=$1 AND tenant_id=$2 AND accepted_at IS NULL AND revoked_at IS NULL AND EXISTS(SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$2 AND user_id=$3 AND role IN('owner','admin'))", ["uuid", "text", "uuid"]),
        ["account.role_events"] = new("account.role_events", "SELECT e.event_id,coalesce(person.email,person.display_name,e.user_id::text),coalesce(actor.email,actor.display_name,e.actor_id::text),e.previous_role,e.role,e.occurred_at FROM app.workspace_role_events e LEFT JOIN app.users person ON person.user_id=e.user_id LEFT JOIN app.users actor ON actor.user_id=e.actor_id WHERE e.tenant_id=$1 ORDER BY e.event_id DESC LIMIT 50", ["text"]),
        ["account.set_member_role"] = new("account.set_member_role", "WITH previous AS MATERIALIZED (SELECT role FROM app.tenant_memberships WHERE tenant_id=$2 AND user_id=$3), changed AS (UPDATE app.tenant_memberships target SET role=$1 WHERE target.tenant_id=$2 AND target.user_id=$3 AND EXISTS(SELECT 1 FROM app.tenant_memberships actor WHERE actor.tenant_id=$2 AND actor.user_id=$4 AND actor.role='owner') AND (target.role<>'owner' OR $1='owner' OR (SELECT count(*) FROM app.tenant_memberships WHERE tenant_id=$2 AND role='owner')>1) RETURNING target.user_id), audit AS (INSERT INTO app.workspace_role_events(tenant_id,user_id,actor_id,previous_role,role) SELECT $2,changed.user_id,$4,previous.role,$1 FROM changed CROSS JOIN previous WHERE previous.role<>$1) SELECT count(*) FROM changed", ["text", "text", "uuid", "uuid"]),
        ["account.review_file"] = new("account.review_file", "SELECT recorded_at,(extract(epoch from recorded_at)*1000000)::bigint::text FROM app.content_receipts WHERE tenant_id=$1 AND user_id=$2 AND file_id=$3 AND principal='user/' || $2::text AND EXISTS (SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2)", ["text", "uuid", "text"]),
        ["account.remove_file"] = new("account.remove_file", "DELETE FROM app.content_receipts WHERE tenant_id=$1 AND user_id=$2 AND file_id=$3 AND principal='user/' || $2::text AND EXISTS (SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2) AND (extract(epoch from recorded_at)*1000000)::bigint::text=$4 RETURNING recorded_at", ["text", "uuid", "text", "text"]),
        ["account.review_turn"] = new("account.review_turn", "SELECT recorded_at,(extract(epoch from recorded_at)*1000000)::bigint::text FROM app.conversation_receipts WHERE tenant_id=$1 AND user_id=$2 AND turn_id=$3 AND session_key=$4 AND EXISTS (SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2)", ["text", "uuid", "text", "text"]),
        ["account.remove_turn"] = new("account.remove_turn", "DELETE FROM app.conversation_receipts WHERE tenant_id=$1 AND user_id=$2 AND turn_id=$3 AND session_key=$4 AND EXISTS (SELECT 1 FROM app.tenant_memberships WHERE tenant_id=$1 AND user_id=$2) AND (extract(epoch from recorded_at)*1000000)::bigint::text=$5 RETURNING recorded_at", ["text", "uuid", "text", "text", "text"]),
        ["account.workspaces"] = new("account.workspaces", "SELECT t.tenant_id,t.display_name,t.kind,m.role FROM app.tenant_memberships m JOIN app.tenants t USING(tenant_id) WHERE m.user_id=$1 ORDER BY t.display_name,t.tenant_id", ["uuid"]),
        ["advisory.lane_exclusive"] = new("advisory.lane_exclusive", "SELECT pg_advisory_lock($1,$2)", ["int4", "int4"]),
        ["advisory.lane_holders"] = new("advisory.lane_holders", "SELECT l.pid,l.mode,coalesce(a.state,'?'),left(coalesce(a.query,''),120) FROM pg_locks l LEFT JOIN pg_stat_activity a USING(pid) WHERE l.locktype='advisory' AND l.granted AND l.database=(SELECT oid FROM pg_database WHERE datname=current_database()) AND l.classid=$1::oid AND l.objid=$2::oid AND l.objsubid=2 ORDER BY l.pid", ["int4", "int4"]),
        ["advisory.lane_release"] = new("advisory.lane_release", "SELECT pg_advisory_unlock($1,$2)", ["int4", "int4"]),
        ["advisory.lane_shared"] = new("advisory.lane_shared", "SELECT pg_advisory_lock_shared($1,$2)", ["int4", "int4"]),
        ["advisory.named_holders"] = new("advisory.named_holders", "WITH k AS (SELECT hashtextextended($1,0) AS key) SELECT a.pid,coalesce(a.state,'?'),coalesce(now()-a.query_start,interval '0'),left(coalesce(a.query,''),200) FROM pg_locks l JOIN k ON l.locktype='advisory' AND l.granted AND l.objsubid=1 AND l.classid=((k.key>>32)&4294967295)::oid AND l.objid=(k.key&4294967295)::oid JOIN pg_stat_activity a USING(pid) WHERE a.pid<>pg_backend_pid()", ["text"]),
        ["advisory.named_transaction"] = new("advisory.named_transaction", "SELECT pg_advisory_xact_lock(hashtextextended($1,0))", ["text"]),
        ["advisory.timeout_local"] = new("advisory.timeout_local", "SELECT set_config('lock_timeout',$1,true)", ["text"]),
        ["advisory.timeout_session"] = new("advisory.timeout_session", "SELECT set_config('lock_timeout',$1,false)", ["text"]),
        ["apikey.by_label"] = new("apikey.by_label", "SELECT key_hash,key_prefix,tenant,label,created_at,revoked_at,last_used_at FROM app.api_keys WHERE label=$1 ORDER BY created_at DESC,key_hash", ["text"]),
        ["apikey.by_tenant"] = new("apikey.by_tenant", "SELECT key_hash,key_prefix,tenant,label,created_at,revoked_at,last_used_at FROM app.api_keys WHERE tenant=$1 ORDER BY created_at DESC,key_hash", ["text"]),
        ["apikey.get"] = new("apikey.get", "SELECT key_hash,key_prefix,tenant,label,created_at,revoked_at,last_used_at FROM app.api_keys WHERE key_hash=$1", ["text"]),
        ["apikey.put"] = new("apikey.put", "INSERT INTO app.api_keys(key_hash,key_prefix,tenant,label,created_at,revoked_at,last_used_at) VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(key_hash) DO NOTHING", ["text", "text", "text", "text", "timestamptz", "timestamptz", "timestamptz"]),
        ["apikey.revoke"] = new("apikey.revoke", "UPDATE app.api_keys SET revoked_at=now() WHERE key_hash=$1 AND revoked_at IS NULL", ["text"]),
        ["apikey.touch"] = new("apikey.touch", "UPDATE app.api_keys SET last_used_at=$2 WHERE key_hash=$1", ["text", "timestamptz"]),
        ["billing.apply_subscription"] = new("billing.apply_subscription", "SELECT tenant,plan_id,status,period_start,period_end,monthly_credits,used_credits, stripe_customer_id,stripe_subscription_id,updated_at,cancel_at_period_end FROM app.apply_subscription($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)", ["text", "text", "text", "timestamptz", "timestamptz", "jsonb", "text", "text", "int8", "bool"]),
        ["billing.begin_webhook"] = new("billing.begin_webhook", "INSERT INTO app.billing_webhook_events(event_id,status,updated_at) VALUES($1,$2,now()) ON CONFLICT(event_id) DO UPDATE SET status=EXCLUDED.status,updated_at=now() WHERE app.billing_webhook_events.status='retryable' OR (app.billing_webhook_events.status LIKE 'processing:%' AND app.billing_webhook_events.updated_at<now()-interval '5 minutes')", ["text", "text"]),
        ["billing.complete_webhook"] = new("billing.complete_webhook", "UPDATE app.billing_webhook_events SET status=$2,updated_at=now() WHERE event_id=$1", ["text", "text"]),
        ["billing.consume_credit"] = new("billing.consume_credit", "SELECT plan_id,remaining,period_end FROM app.consume_credit($1,$2,$3)", ["text", "text", "int4"]),
        ["billing.deactivate_subscription"] = new("billing.deactivate_subscription", "UPDATE app.billing_entitlements SET status=$1,updated_at=now() WHERE stripe_subscription_id=$2 AND status<>'replaced' RETURNING tenant,plan_id,status,period_start,period_end,monthly_credits,used_credits, stripe_customer_id,stripe_subscription_id,updated_at,cancel_at_period_end", ["text", "text"]),
        ["billing.entitlements"] = new("billing.entitlements", "SELECT tenant,plan_id,status,period_start,period_end,monthly_credits,used_credits, stripe_customer_id,stripe_subscription_id,updated_at,cancel_at_period_end FROM app.billing_entitlements WHERE tenant=$1 ORDER BY plan_id", ["text"]),
        ["billing.get_config"] = new("billing.get_config", "SELECT value FROM app.billing_config WHERE key=$1", ["text"]),
        ["billing.get_quote"] = new("billing.get_quote", "SELECT quote_id,tenant,service_id,units,amount_cents,currency,status,consumed,stripe_session_id,stripe_checkout_url,created_at,expires_at FROM app.billing_quotes WHERE quote_id=$1", ["text"]),
        ["billing.get_stripe_price"] = new("billing.get_stripe_price", "SELECT stripe_price_id FROM app.stripe_price_map WHERE lookup_key=$1", ["text"]),
        ["billing.probe_quotes"] = new("billing.probe_quotes", "SELECT 1 FROM app.billing_quotes LIMIT 1", []),
        ["billing.put_quote"] = new("billing.put_quote", "INSERT INTO app.billing_quotes(quote_id,tenant,service_id,units,amount_cents,currency,status,consumed,stripe_session_id,stripe_checkout_url,created_at,expires_at) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) ON CONFLICT(quote_id) DO UPDATE SET tenant=EXCLUDED.tenant,service_id=EXCLUDED.service_id,units=EXCLUDED.units,amount_cents=EXCLUDED.amount_cents,currency=EXCLUDED.currency,status=EXCLUDED.status,consumed=EXCLUDED.consumed,stripe_session_id=EXCLUDED.stripe_session_id,stripe_checkout_url=EXCLUDED.stripe_checkout_url,created_at=EXCLUDED.created_at,expires_at=EXCLUDED.expires_at", ["text", "text", "text", "int4", "int8", "text", "text", "bool", "text", "text", "timestamptz", "timestamptz"]),
        ["billing.record_royalties_batch"] = new("billing.record_royalties_batch", "INSERT INTO app.billing_royalties(quote_id,payer_tenant,service_id,source_id,source_owner_tenant,share_bp,royalty_cents,hit_count,total_weight,executed_at) SELECT * FROM unnest($1::text[],$2::text[],$3::text[],$4::text[],$5::text[],$6::int4[],$7::int8[],$8::int8[],$9::float8[],$10::timestamptz[]) ON CONFLICT(quote_id,source_id) DO UPDATE SET payer_tenant=EXCLUDED.payer_tenant,service_id=EXCLUDED.service_id,source_owner_tenant=EXCLUDED.source_owner_tenant,share_bp=EXCLUDED.share_bp,royalty_cents=EXCLUDED.royalty_cents,hit_count=EXCLUDED.hit_count,total_weight=EXCLUDED.total_weight,executed_at=EXCLUDED.executed_at", ["text[]", "text[]", "text[]", "text[]", "text[]", "int4[]", "int8[]", "int8[]", "float8[]", "timestamptz[]"]),
        ["billing.record_royalty"] = new("billing.record_royalty", "INSERT INTO app.billing_royalties(quote_id,payer_tenant,service_id,source_id,source_owner_tenant,share_bp,royalty_cents,hit_count,total_weight,executed_at) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10) ON CONFLICT(quote_id,source_id) DO UPDATE SET payer_tenant=EXCLUDED.payer_tenant,service_id=EXCLUDED.service_id,source_owner_tenant=EXCLUDED.source_owner_tenant,share_bp=EXCLUDED.share_bp,royalty_cents=EXCLUDED.royalty_cents,hit_count=EXCLUDED.hit_count,total_weight=EXCLUDED.total_weight,executed_at=EXCLUDED.executed_at", ["text", "text", "text", "text", "text", "int4", "int8", "int8", "float8", "timestamptz"]),
        ["billing.record_usage"] = new("billing.record_usage", "INSERT INTO app.billing_usage(quote_id,tenant,service_id,units,amount_cents,executed_at) VALUES($1,$2,$3,$4,$5,$6)", ["text", "text", "text", "int4", "int8", "timestamptz"]),
        ["billing.royalties_by_source"] = new("billing.royalties_by_source", "SELECT quote_id,payer_tenant,service_id,source_id,source_owner_tenant,share_bp,royalty_cents,hit_count,total_weight,executed_at FROM app.billing_royalties WHERE source_id=$1 ORDER BY executed_at DESC,id DESC", ["text"]),
        ["billing.royalties_by_tenant"] = new("billing.royalties_by_tenant", "SELECT quote_id,payer_tenant,service_id,source_id,source_owner_tenant,share_bp,royalty_cents,hit_count,total_weight,executed_at FROM app.billing_royalties WHERE payer_tenant=$1 OR source_owner_tenant=$1 ORDER BY executed_at DESC,id DESC", ["text"]),
        ["billing.set_config"] = new("billing.set_config", "INSERT INTO app.billing_config(key,value,updated_at) VALUES($1,$2,now()) ON CONFLICT(key) DO UPDATE SET value=EXCLUDED.value,updated_at=now()", ["text", "text"]),
        ["billing.set_stripe_price"] = new("billing.set_stripe_price", "INSERT INTO app.stripe_price_map(lookup_key,stripe_price_id,updated_at) VALUES($1,$2,now()) ON CONFLICT(lookup_key) DO UPDATE SET stripe_price_id=EXCLUDED.stripe_price_id,updated_at=now()", ["text", "text"]),
        ["billing.usage_by_tenant"] = new("billing.usage_by_tenant", "SELECT quote_id,tenant,service_id,units,amount_cents,executed_at FROM app.billing_usage WHERE tenant=$1 ORDER BY executed_at DESC,id DESC", ["text"]),
        ["billing.webhook_status"] = new("billing.webhook_status", "SELECT status FROM app.billing_webhook_events WHERE event_id=$1", ["text"]),
        ["chess.continuations"] = new("chess.continuations", "SELECT child_pos, rating, deviation, games FROM public.laplace_chess_continuations($1::bytea, $2::bytea[], $3::int4)", ["bytea", "bytea[]", "int4"]),
        ["chess.db_identity"] = new("chess.db_identity", "SELECT system_identifier::text, current_database() FROM pg_control_system()", []),
        ["chess.transition_standings"] = new("chess.transition_standings", "SELECT public.blake3_send(s.claim), (s.rating - 2.0 * s.deviation), s.deviation, s.matches\nFROM public.laplace_standings(ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS u(id))) AS s", ["bytea[]"]),
        ["competition.advance"] = new("competition.advance", "UPDATE app.competition_slots d SET entrant_id=s.entrant_id FROM app.competition_slots s WHERE d.competition_id=$1 AND d.from_match=$2 AND s.competition_id=$1 AND s.match_id=$2 AND s.place=d.from_place", ["uuid", "text"]),
        ["competition.create"] = new("competition.create", "INSERT INTO app.competitions(competition_id,tenant,title,format) VALUES($1,$2,$3,$4)", ["uuid", "text", "text", "text"]),
        ["competition.delete"] = new("competition.delete", "DELETE FROM app.competitions WHERE competition_id=$1 AND tenant=$2", ["uuid", "text"]),
        ["competition.entrants"] = new("competition.entrants", "SELECT entrant_id,name,seed FROM app.competition_entrants WHERE competition_id=$1 ORDER BY seed NULLS LAST,created_at,entrant_id", ["uuid"]),
        ["competition.finish_match"] = new("competition.finish_match", "UPDATE app.competition_matches m SET state='final' WHERE m.competition_id=$1 AND m.match_id=$2 AND NOT EXISTS(SELECT 1 FROM app.competition_slots d JOIN app.competition_matches n ON n.competition_id=d.competition_id AND n.match_id=d.match_id WHERE d.competition_id=$1 AND d.from_match=$2 AND n.state='final')", ["uuid", "text"]),
        ["competition.get"] = new("competition.get", "SELECT competition_id,tenant,title,format,status,created_at,started_at FROM app.competitions WHERE competition_id=$1", ["uuid"]),
        ["competition.hold"] = new("competition.hold", "SELECT NOT l.covered AND l.lapsed_at IS NOT NULL,CASE WHEN l.covered THEN NULL ELSE GREATEST(COALESCE(c.started_at,c.created_at),COALESCE(l.lapsed_at,'-infinity'))+make_interval(days=>$3) END FROM app.competitions c,app.plan_lapse(c.tenant,$2) l WHERE c.competition_id=$1", ["uuid", "text", "int4"]),
        ["competition.hold_tenant"] = new("competition.hold_tenant", "SELECT NOT l.covered AND l.lapsed_at IS NOT NULL,l.lapsed_at+make_interval(days=>$3) FROM app.plan_lapse($1,$2) l", ["text", "text", "int4"]),
        ["competition.list"] = new("competition.list", "SELECT c.competition_id,c.title,c.format,c.status,c.created_at,(SELECT count(*) FROM app.competition_entrants e WHERE e.competition_id=c.competition_id),s.session_id,s.title,m.session_id IS NOT NULL FROM app.competitions c LEFT JOIN app.competition_session_events m ON m.competition_id=c.competition_id LEFT JOIN app.competition_sessions s ON s.session_id=m.session_id AND s.tenant=c.tenant WHERE c.tenant=$1 ORDER BY c.created_at DESC,c.competition_id DESC LIMIT $2 OFFSET $3", ["text","int4","int4"]),
        ["competition.lock"] = new("competition.lock", "SELECT format,status FROM app.competitions WHERE competition_id=$1 AND tenant=$2 FOR UPDATE", ["uuid", "text"]),
        ["competition.match_slots"] = new("competition.match_slots", "SELECT count(*),count(entrant_id) FROM app.competition_slots WHERE competition_id=$1 AND match_id=$2", ["uuid", "text"]),
        ["competition.matches"] = new("competition.matches", "SELECT m.match_id,m.stage,m.round,m.name,m.state,s.slot,s.entrant_id,s.from_match,s.from_place,s.score,s.place FROM app.competition_matches m JOIN app.competition_slots s ON s.competition_id=m.competition_id AND s.match_id=m.match_id WHERE m.competition_id=$1 ORDER BY m.ordinal,s.slot", ["uuid"]),
        ["competition.pairing"] = new("competition.pairing", "SELECT pairing FROM app.competition_draws WHERE competition_id=$1", ["uuid"]),
        ["competition.purge"] = new("competition.purge", "DELETE FROM app.competitions WHERE competition_id IN(SELECT c.competition_id FROM app.competitions c,app.plan_lapse(c.tenant,$1) l WHERE NOT l.covered AND GREATEST(COALESCE(c.started_at,c.created_at),COALESCE(l.lapsed_at,'-infinity'))<now()-make_interval(days=>$2))", ["text", "int4"]),
        ["competition.purge_sessions"] = new("competition.purge_sessions", "DELETE FROM app.competition_sessions WHERE session_id IN(SELECT s.session_id FROM app.competition_sessions s,app.plan_lapse(s.tenant,$1) l WHERE NOT l.covered AND s.created_at<now()-make_interval(days=>$2) AND NOT EXISTS(SELECT 1 FROM app.competition_session_events m WHERE m.session_id=s.session_id))", ["text", "int4"]),
        ["competition.put_matches"] = new("competition.put_matches", "INSERT INTO app.competition_matches(competition_id,match_id,ordinal,stage,round,name) SELECT $1,m.match_id,m.ordinal,m.stage,m.round,m.name FROM unnest($2::text[],$3::int4[],$4::text[],$5::int4[],$6::text[]) AS m(match_id,ordinal,stage,round,name)", ["uuid", "text[]", "int4[]", "text[]", "int4[]", "text[]"]),
        ["competition.put_pairing"] = new("competition.put_pairing", "INSERT INTO app.competition_draws(competition_id,pairing) VALUES($1,$2) ON CONFLICT (competition_id) DO UPDATE SET pairing=EXCLUDED.pairing", ["uuid", "text"]),
        ["competition.put_result"] = new("competition.put_result", "UPDATE app.competition_slots s SET score=r.score,place=r.place FROM unnest($3::int2[],$4::text[],$5::int2[]) AS r(slot,score,place) WHERE s.competition_id=$1 AND s.match_id=$2 AND s.slot=r.slot", ["uuid", "text", "int2[]", "text[]", "int2[]"]),
        ["competition.put_slots"] = new("competition.put_slots", "INSERT INTO app.competition_slots(competition_id,match_id,slot,entrant_id,from_match,from_place) SELECT $1,s.match_id,s.slot,s.entrant_id,s.from_match,s.from_place FROM unnest($2::text[],$3::int2[],$4::uuid[],$5::text[],$6::int2[]) AS s(match_id,slot,entrant_id,from_match,from_place)", ["uuid", "text[]", "int2[]", "uuid[]", "text[]", "int2[]"]),
        ["competition.record"] = new("competition.record", "SELECT s.entrant_id,count(*) FILTER (WHERE s.place=1),count(*) FILTER (WHERE s.place>1) FROM app.competition_slots s JOIN app.competition_matches m ON m.competition_id=s.competition_id AND m.match_id=s.match_id JOIN app.competition_entrants e ON e.competition_id=s.competition_id AND e.entrant_id=s.entrant_id WHERE s.competition_id=$1 AND m.state='final' GROUP BY s.entrant_id,e.seed ORDER BY 2 DESC,3,e.seed", ["uuid"]),
        ["competition.reformat"] = new("competition.reformat", "UPDATE app.competitions SET format=$2 WHERE competition_id=$1 AND status='registration'", ["uuid", "text"]),
        ["competition.register"] = new("competition.register", "INSERT INTO app.competition_entrants(competition_id,entrant_id,name) SELECT c.competition_id,$2,$3 FROM app.competitions c WHERE c.competition_id=$1 AND c.status='registration' AND (SELECT count(*) FROM app.competition_entrants e WHERE e.competition_id=c.competition_id)<$4 ON CONFLICT DO NOTHING", ["uuid", "uuid", "text", "int4"]),
        ["competition.register_many"] = new("competition.register_many", "INSERT INTO app.competition_entrants(competition_id,entrant_id,name,created_at) SELECT c.competition_id,n.entrant_id,n.name,clock_timestamp()+n.ord*interval '1 microsecond' FROM app.competitions c,LATERAL(SELECT u.entrant_id,u.name,row_number() OVER (ORDER BY u.ord) AS ord FROM unnest($3::uuid[],$4::text[]) WITH ORDINALITY u(entrant_id,name,ord) WHERE NOT EXISTS(SELECT 1 FROM app.competition_entrants e WHERE e.competition_id=c.competition_id AND lower(e.name)=lower(u.name))) n WHERE c.competition_id=$1 AND c.tenant=$2 AND c.status='registration' AND n.ord<=$5-(SELECT count(*) FROM app.competition_entrants e WHERE e.competition_id=c.competition_id) ON CONFLICT DO NOTHING", ["uuid", "text", "uuid[]", "text[]", "int4"]),
        ["competition.seed"] = new("competition.seed", "UPDATE app.competition_entrants e SET seed=s.n::int FROM unnest($2::uuid[]) WITH ORDINALITY s(entrant_id,n) WHERE e.competition_id=$1 AND e.entrant_id=s.entrant_id", ["uuid", "uuid[]"]),
        ["competition.session_cover"] = new("competition.session_cover", "UPDATE app.competition_sessions SET covered_until=now()+make_interval(hours=>$2) WHERE session_id=$1", ["uuid", "int4"]),
        ["competition.session_create"] = new("competition.session_create", "INSERT INTO app.competition_sessions(session_id,tenant,title) VALUES($1,$2,$3)", ["uuid", "text", "text"]),
        ["competition.session_join"] = new("competition.session_join", "INSERT INTO app.competition_session_events(competition_id,session_id) SELECT c.competition_id,s.session_id FROM app.competitions c,app.competition_sessions s WHERE c.competition_id=$1 AND s.session_id=$2 AND c.tenant=$3 AND s.tenant=$3", ["uuid", "uuid", "text"]),
        ["competition.session_of"] = new("competition.session_of", "SELECT s.session_id,s.title,COALESCE(s.covered_until>now(),false) FROM app.competition_session_events m JOIN app.competition_sessions s ON s.session_id=m.session_id WHERE m.competition_id=$1 FOR UPDATE OF s", ["uuid"]),
        ["competition.session_title"] = new("competition.session_title", "SELECT s.session_id,s.title,COALESCE(s.covered_until>now(),false) FROM app.competition_session_events m JOIN app.competition_sessions s ON s.session_id=m.session_id WHERE m.competition_id=$1", ["uuid"]),
        ["competition.sessions"] = new("competition.sessions", "SELECT session_id,title,created_at,covered_until FROM app.competition_sessions WHERE tenant=$1 ORDER BY created_at DESC,session_id DESC LIMIT $2 OFFSET $3", ["text","int4","int4"]),
        ["competition.start"] = new("competition.start", "UPDATE app.competitions SET status='running',started_at=now() WHERE competition_id=$1 AND status='registration'", ["uuid"]),
        ["competition.withdraw"] = new("competition.withdraw", "DELETE FROM app.competition_entrants e USING app.competitions c WHERE e.competition_id=$1 AND e.entrant_id=$2 AND c.competition_id=e.competition_id AND c.tenant=$3 AND c.status='registration'", ["uuid", "uuid", "text"]),
        ["conversation.resolve_refs_with_labels"] = new("conversation.resolve_refs_with_labels", "SELECT ordinal, id, label, present FROM public.laplace_resolve_refs($1,$2)", ["bytea[]", "text[]"]),
        ["display.labels"] = new("display.labels", "SELECT encode(f.id, 'hex'), coalesce(f.label, encode(f.id, 'hex')), f.tier FROM public.laplace_entity_facets(array_remove(($1)::bytea[], NULL), 160) f", ["bytea[]"]),
        ["entity.facets"] = new("entity.facets", "SELECT f.id, coalesce(f.tier, 0)::smallint, NULL::bytea FROM public.laplace_entity_facets($1::bytea[], 160) f WHERE f.present ORDER BY f.id", ["bytea[]"]),
        ["identity.account"] = new("identity.account", "SELECT u.user_id,m.tenant_id,m.role,i.provider,u.email,u.display_name,u.avatar_url FROM app.external_identities i JOIN app.users u ON u.user_id=i.user_id JOIN app.tenant_memberships m ON m.user_id=u.user_id JOIN app.tenants t ON t.tenant_id=m.tenant_id WHERE i.provider=$1 AND i.issuer=$2 AND i.subject=$3 ORDER BY CASE t.kind WHEN 'personal' THEN 0 ELSE 1 END, CASE m.role WHEN 'owner' THEN 0 WHEN 'admin' THEN 1 ELSE 2 END,m.created_at,m.tenant_id LIMIT 1", ["text", "text", "text"]),
        ["identity.admit_content"] = new("identity.admit_content", "INSERT INTO app.content_receipts(tenant_id,principal,user_id,file_id,protected_receipt) VALUES($1,$2,$3,$4,$5) ON CONFLICT(tenant_id,principal,file_id) DO UPDATE SET recorded_at=now(),protected_receipt=excluded.protected_receipt", ["text","text","uuid","text","bytea"]),
        ["identity.content_receipts"] = new("identity.content_receipts", "SELECT file_id,protected_receipt FROM app.content_receipts WHERE tenant_id=$1 AND principal=$2 AND ($3='' OR file_id=$3) ORDER BY recorded_at DESC,file_id LIMIT $4", ["text","text","text","int4"]),
        ["identity.put_receipt"] = new("identity.put_receipt", "INSERT INTO app.conversation_receipts(tenant_id,user_id,session_key,turn_id,response_id,protected_receipt) SELECT tenant_id,user_id,session_key,$4,$5,$6 FROM app.conversation_sessions WHERE tenant_id=$1 AND user_id=$2 AND session_key=$3 AND archived_at IS NULL ON CONFLICT DO NOTHING", ["text", "uuid", "text", "text", "text", "bytea"]),
        ["identity.receipt"] = new("identity.receipt", "SELECT r.protected_receipt FROM app.conversation_receipts r JOIN app.conversation_sessions s USING(tenant_id,user_id,session_key) WHERE r.tenant_id=$1 AND r.user_id=$2 AND r.session_key=$3 AND s.archived_at IS NULL AND r.turn_id=$4 AND r.response_id=$5", ["text", "uuid", "text", "text", "text"]),
        ["identity.recent_receipts"] = new("identity.recent_receipts", "SELECT r.turn_id,r.response_id,r.recorded_at FROM app.conversation_receipts r JOIN app.conversation_sessions s USING(tenant_id,user_id,session_key) WHERE r.tenant_id=$1 AND r.user_id=$2 AND r.session_key=$3 AND s.archived_at IS NULL ORDER BY r.recorded_at DESC,r.turn_id LIMIT 50", ["text", "uuid", "text"]),
        ["identity.conversations"] = new("identity.conversations", "SELECT session_key,title,created_at,last_turn_at FROM app.conversation_sessions WHERE user_id=$1 AND tenant_id=$2 AND archived_at IS NULL ORDER BY last_turn_at DESC,session_key", ["uuid", "text"]),
        ["identity.create_account"] = new("identity.create_account", "WITH new_user AS (INSERT INTO app.users(user_id,display_name,email,avatar_url) VALUES($1,$9,$8,$10) RETURNING user_id), new_tenant AS (INSERT INTO app.tenants(tenant_id,display_name,kind) VALUES($3,$4,'personal') RETURNING tenant_id), new_identity AS (INSERT INTO app.external_identities(identity_id,user_id,provider,issuer,subject,email) SELECT $2,user_id,$5,$6,$7,$8 FROM new_user RETURNING user_id) INSERT INTO app.tenant_memberships(tenant_id,user_id,role) SELECT t.tenant_id,i.user_id,'owner' FROM new_tenant t CROSS JOIN new_identity i", ["uuid", "uuid", "text", "text", "text", "text", "text", "text", "text", "text"]),
        ["identity.put_session"] = new("identity.put_session", "INSERT INTO app.web_sessions(session_id,user_id,tenant_id,ticket,created_at,last_seen_at,expires_at,revoked_at) VALUES($1,$2,$3,$4,$5,$6,$7,NULL) ON CONFLICT(session_id) DO UPDATE SET ticket=EXCLUDED.ticket, last_seen_at=EXCLUDED.last_seen_at,expires_at=EXCLUDED.expires_at WHERE app.web_sessions.user_id=EXCLUDED.user_id AND app.web_sessions.tenant_id=EXCLUDED.tenant_id AND app.web_sessions.revoked_at IS NULL", ["text", "uuid", "text", "bytea", "timestamptz", "timestamptz", "timestamptz"]),
        ["identity.revoke_session"] = new("identity.revoke_session", "UPDATE app.web_sessions SET revoked_at=now() WHERE session_id=$1 AND user_id=$2 AND revoked_at IS NULL", ["text", "uuid"]),
        ["identity.revoke_workspace_sessions"] = new("identity.revoke_workspace_sessions", "UPDATE app.web_sessions SET revoked_at=now() WHERE tenant_id=$1 AND user_id=$2 AND revoked_at IS NULL", ["text", "uuid"]),
        ["identity.session"] = new("identity.session", "SELECT session_id,user_id,tenant_id,ticket,created_at,last_seen_at,expires_at,revoked_at FROM app.web_sessions WHERE session_id=$1 AND revoked_at IS NULL AND expires_at>now()", ["text"]),
        ["identity.sessions"] = new("identity.sessions", "SELECT session_id,user_id,tenant_id,ticket,created_at,last_seen_at,expires_at,revoked_at FROM app.web_sessions WHERE user_id=$1 AND revoked_at IS NULL AND expires_at>now() ORDER BY last_seen_at DESC,session_id", ["uuid"]),
        ["identity.update_profile"] = new("identity.update_profile", "WITH profile AS (UPDATE app.users SET display_name=COALESCE($6,display_name),email=COALESCE($5,email), avatar_url=COALESCE($7,avatar_url),updated_at=now() WHERE user_id=$1 RETURNING user_id) UPDATE app.external_identities SET email=COALESCE($5,email),last_login_at=now() WHERE provider=$2 AND issuer=$3 AND subject=$4 AND user_id IN(SELECT user_id FROM profile)", ["uuid", "text", "text", "text", "text", "text", "text"]),
        ["identity.upsert_client"] = new("identity.upsert_client", "INSERT INTO app.auth_clients(provider,client_id,authority,enabled,updated_at) VALUES($1,$2,$3,true,now()) ON CONFLICT(provider) DO UPDATE SET client_id=EXCLUDED.client_id,authority=EXCLUDED.authority,enabled=true,updated_at=now()", ["text", "text", "text"]),
        ["identity.upsert_conversation"] = new("identity.upsert_conversation", "INSERT INTO app.conversation_sessions(tenant_id,session_key,user_id,title,created_at,last_turn_at) VALUES($1,$2,$3,$4,now(),now()) ON CONFLICT(tenant_id,session_key) DO UPDATE SET last_turn_at=now(), title=COALESCE(app.conversation_sessions.title,EXCLUDED.title) WHERE app.conversation_sessions.user_id=EXCLUDED.user_id", ["text", "text", "uuid", "text"]),
        ["leaders.native_named"] = new("leaders.native_named", "SELECT lb.band, lb.band_name, encode(lb.id, 'hex'), lb.parts_json, lb.confidence, lb.witnesses, coalesce(lb.label, '') AS trajectory FROM (SELECT l.* FROM (SELECT 1 WHERE 0 = ANY($1::int4[])) _g0 CROSS JOIN LATERAL public.laplace_leaderboard(NULL::int4[], greatest(1, $2), 0, 1::bigint, 160, $3::text, NULL::smallint, false) l UNION ALL SELECT l.* FROM (SELECT bands FROM (SELECT ARRAY(SELECT DISTINCT b FROM unnest($1::int4[]) AS u(b) WHERE b <> 0 ORDER BY b) AS bands) s WHERE cardinality(s.bands) > 0) req CROSS JOIN LATERAL public.laplace_leaderboard(req.bands, greatest(1, $2), 0, 1::bigint, 160, $3::text, NULL::smallint, false) l) lb ORDER BY lb.band ASC, lb.confidence DESC, lb.matches DESC, lb.id ASC", ["int4[]", "int4", "text"]),
        ["migration.app_tables_present"] = new("migration.app_tables_present", "SELECT bool_and(to_regclass(name) IS NOT NULL) FROM unnest(ARRAY['app.users','app.external_identities','app.platform_roles','app.api_keys','app.billing_quotes','app.billing_royalties']) AS required(name)", []),
        ["migration.application_schema"] = new("migration.application_schema", "CREATE SCHEMA app", []),
        ["migration.application_schema_owner"] = new("migration.application_schema_owner", "CREATE SCHEMA app AUTHORIZATION {owner}", []),
        ["migration.canonical_substrate"] = new("migration.canonical_substrate", "CREATE EXTENSION IF NOT EXISTS laplace WITH SCHEMA public; ALTER EXTENSION laplace UPDATE; DO $canonical$ BEGIN IF NOT EXISTS (SELECT FROM pg_extension e JOIN pg_namespace n ON n.oid=e.extnamespace WHERE e.extname='laplace' AND n.nspname='public') THEN RAISE EXCEPTION 'The canonical laplace extension must own the public substrate'; END IF; IF NOT EXISTS (SELECT FROM pg_type t JOIN pg_depend d ON d.objid=t.oid AND d.classid='pg_type'::regclass JOIN pg_extension e ON e.oid=d.refobjid AND d.refclassid='pg_extension'::regclass WHERE t.oid=to_regtype('public.blake3') AND t.typlen=16 AND e.extname='laplace' AND d.deptype='e') OR to_regtype('public.blake3[]') IS NULL THEN RAISE EXCEPTION 'Canonical fixed-width blake3 identity type is not installed'; END IF; IF to_regclass('public.entity') IS NULL OR to_regclass('public.physicality') IS NULL OR to_regclass('public.attestation') IS NULL OR to_regclass('public.consensus') IS NULL THEN RAISE EXCEPTION 'Canonical 4-table substrate (entity, physicality, attestation, consensus) is missing'; END IF; PERFORM public.laplace_restore_function_bindings(); PERFORM public.laplace_ensure_stage(); END $canonical$;", []),
        ["migration.canonical_substrate_status"] = new("migration.canonical_substrate_status", "SELECT current_database(), extversion, public.laplace_fingerprint(), public.laplace_highway_fingerprint() FROM pg_extension WHERE extname='laplace'", []),
        ["migration.cutover_sessions"] = new("migration.cutover_sessions", "SELECT pg_terminate_backend(pid,5000) FROM pg_stat_activity WHERE datname=ANY($1) AND pid<>pg_backend_pid()", ["text[]"]),
        ["migration.database_access"] = new("migration.database_access", "SELECT 'GRANT '||a.privilege_type||' ON DATABASE ',\n       ' TO '||CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END\n       ||CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END\nFROM pg_database d, LATERAL aclexplode(COALESCE(d.datacl,acldefault('d',d.datdba))) a\nWHERE d.datname=$1", ["text"]),
        ["migration.database_block"] = new("migration.database_block", "ALTER DATABASE {database} ALLOW_CONNECTIONS false", []),
        ["migration.database_create"] = new("migration.database_create", "CREATE DATABASE {database} {options}", []),
        ["migration.database_drop"] = new("migration.database_drop", "DROP DATABASE {database} WITH (FORCE)", []),
        ["migration.database_exists"] = new("migration.database_exists", "SELECT EXISTS (SELECT FROM pg_database WHERE datname=$1)", ["text"]),
        ["migration.database_options"] = new("migration.database_options", "SELECT format('OWNER %I TEMPLATE template0 ENCODING %L LOCALE_PROVIDER %s LC_COLLATE %L LC_CTYPE %L TABLESPACE %I CONNECTION LIMIT %s',\n    pg_get_userbyid(d.datdba), pg_encoding_to_char(d.encoding),\n    CASE d.datlocprovider WHEN 'i' THEN 'icu' WHEN 'b' THEN 'builtin' ELSE 'libc' END,\n    d.datcollate, d.datctype, t.spcname, d.datconnlimit)\n    || CASE WHEN d.datlocprovider='i' THEN format(' ICU_LOCALE %L',d.datlocale)\n            WHEN d.datlocprovider='b' THEN format(' BUILTIN_LOCALE %L',d.datlocale) ELSE '' END\n    || CASE WHEN d.daticurules IS NOT NULL THEN format(' ICU_RULES %L',d.daticurules) ELSE '' END\n    || CASE WHEN d.datcollversion IS NOT NULL THEN format(' COLLATION_VERSION %L',d.datcollversion) ELSE '' END\nFROM pg_database d JOIN pg_tablespace t ON t.oid=d.dattablespace\nWHERE d.datname=$1 AND NOT d.datistemplate AND d.datallowconn AND d.datconnlimit>=-1", ["text"]),
        ["migration.database_rename"] = new("migration.database_rename", "ALTER DATABASE {database} RENAME TO {replacement}", []),
        ["migration.database_reopen"] = new("migration.database_reopen", "ALTER DATABASE {database} ALLOW_CONNECTIONS true", []),
        ["migration.database_revoke_public"] = new("migration.database_revoke_public", "REVOKE ALL ON DATABASE {database} FROM PUBLIC", []),
        ["migration.database_settings"] = new("migration.database_settings", "SELECT CASE WHEN s.setrole=0 THEN 'ALTER DATABASE ' ELSE format('ALTER ROLE %I IN DATABASE ',pg_get_userbyid(s.setrole)) END,\n       format(' SET %I TO %L',split_part(v,'=',1),substr(v,strpos(v,'=')+1))\nFROM pg_db_role_setting s JOIN pg_database d ON d.oid=s.setdatabase,\n     LATERAL unnest(s.setconfig) v\nWHERE d.datname=$1 ORDER BY s.setrole,v", ["text"]),
        ["migration.declaration_present"] = new("migration.declaration_present", "SELECT to_regclass($1) IS NOT NULL", ["text"]),
        ["migration.declared_seed_snapshot"] = new("migration.declared_seed_snapshot", "SELECT 'tenant '||tenant_id,kind FROM app.tenants UNION ALL SELECT 'platform-role '||user_id::text,role FROM app.platform_roles ORDER BY 1,2", []),
        ["migration.declared_snapshot"] = new("migration.declared_snapshot", "WITH ns AS (SELECT oid,nspname FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname<>'information_schema')\nSELECT key,value FROM (\nSELECT 'extension '||extname AS key,extversion AS value FROM pg_extension\nUNION ALL SELECT 'schema '||nspname,pg_get_userbyid(nspowner)||' '||coalesce(nspacl::text,'') FROM pg_namespace\n  WHERE nspname !~ '^pg_' AND nspname<>'information_schema'\nUNION ALL SELECT 'relation '||n.nspname||'.'||c.relname,\n  c.relkind::text||' '||pg_get_userbyid(c.relowner)||' '||coalesce(c.relacl::text,'')||' '||coalesce((SELECT md5(string_agg(\n    a.attname||':'||format_type(a.atttypid,a.atttypmod)||':'||a.attnotnull::text,',' ORDER BY a.attnum))\n    FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped),'')\n  FROM pg_class c JOIN ns n ON n.oid=c.relnamespace WHERE c.relkind IN ('r','p','v','m','f','S')\nUNION ALL SELECT 'index '||n.nspname||'.'||c.relname,pg_get_indexdef(c.oid)\n  FROM pg_class c JOIN ns n ON n.oid=c.relnamespace WHERE c.relkind IN ('i','I')\nUNION ALL SELECT 'trigger '||t.tgrelid::regclass::text||' '||t.tgname,pg_get_triggerdef(t.oid)\n  FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN ns n ON n.oid=c.relnamespace WHERE NOT t.tgisinternal\nUNION ALL SELECT 'constraint '||k.conrelid::regclass::text||' '||k.conname,pg_get_constraintdef(k.oid)\n  FROM pg_constraint k JOIN ns n ON n.oid=k.connamespace WHERE k.conrelid<>0\nUNION ALL SELECT 'function '||n.nspname||'.'||p.proname||'('||pg_get_function_identity_arguments(p.oid)||')',\n  md5(p.prosrc||coalesce(pg_get_function_sqlbody(p.oid),''))||' '||pg_get_userbyid(p.proowner)||' '||coalesce(p.proacl::text,'')\n  ||' '||coalesce(p.proconfig::text,'')\n  FROM pg_proc p JOIN ns n ON n.oid=p.pronamespace\nUNION ALL SELECT 'default-acl '||pg_get_userbyid(d.defaclrole)||' '||coalesce(d.defaclnamespace::regnamespace::text,'-')||' '||d.defaclobjtype::text,\n  d.defaclacl::text FROM pg_default_acl d\nUNION ALL SELECT 'membership '||m.roleid::regrole::text||' '||m.member::regrole::text,m.admin_option::text FROM pg_auth_members m\nUNION ALL SELECT 'database-acl',coalesce(datacl::text,'') FROM pg_database WHERE datname=current_database()\nUNION ALL SELECT 'database-setting '||CASE WHEN s.setrole=0 THEN '*' ELSE pg_get_userbyid(s.setrole) END||' '||split_part(v,'=',1),\n  substr(v,strpos(v,'=')+1)\n  FROM pg_db_role_setting s,LATERAL unnest(s.setconfig) v WHERE s.setdatabase=(SELECT oid FROM pg_database WHERE datname=current_database())\n) declared ORDER BY key,value", []),
        ["migration.object_access"] = new("migration.object_access", "WITH objects AS (\n    SELECT 'SCHEMA '||quote_ident(nspname) AS target,nspacl AS acl,nspowner AS owner\n    FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname<>'information_schema'\n    UNION ALL\n    SELECT CASE WHEN c.relkind='S' THEN 'SEQUENCE ' ELSE 'TABLE ' END||format('%I.%I',n.nspname,c.relname),c.relacl,c.relowner\n    FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema' AND c.relkind IN ('r','p','v','m','f','S')\n    UNION ALL\n    SELECT CASE WHEN p.prokind='p' THEN 'PROCEDURE ' ELSE 'FUNCTION ' END||format('%I.%I(%s)',n.nspname,p.proname,pg_get_function_identity_arguments(p.oid)),p.proacl,p.proowner\n    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'\n    UNION ALL\n    SELECT 'TYPE '||format('%I.%I',n.nspname,t.typname),t.typacl,t.typowner\n    FROM pg_type t JOIN pg_namespace n ON n.oid=t.typnamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'\n)\n, defaults AS (\n    SELECT 'ALTER DEFAULT PRIVILEGES FOR ROLE '||quote_ident(pg_get_userbyid(d.defaclrole))\n        ||CASE WHEN n.oid IS NULL THEN '' ELSE ' IN SCHEMA '||quote_ident(n.nspname) END AS prefix,\n        CASE d.defaclobjtype WHEN 'r' THEN 'TABLES' WHEN 'S' THEN 'SEQUENCES' WHEN 'f' THEN 'FUNCTIONS'\n            WHEN 'T' THEN 'TYPES' WHEN 'n' THEN 'SCHEMAS' END AS kind,d.defaclacl AS acl,\n        CASE WHEN n.oid IS NULL THEN '' ELSE 'SCHEMA '||quote_ident(n.nspname) END AS target\n    FROM pg_default_acl d LEFT JOIN pg_namespace n ON n.oid=d.defaclnamespace\n), statements AS (\n    SELECT 0 AS ordinal,'REVOKE ALL ON '||target||' FROM PUBLIC' AS sql,target FROM objects WHERE acl IS NOT NULL\n    UNION ALL\n    SELECT 1,'GRANT '||a.privilege_type||' ON '||o.target||' TO '\n        ||CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END\n        ||CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END,o.target\n    FROM objects o,LATERAL aclexplode(o.acl) a\n    UNION ALL\n    SELECT 2,prefix||' REVOKE ALL ON '||kind||' FROM PUBLIC',target FROM defaults\n    UNION ALL\n    SELECT 3,d.prefix||' GRANT '||a.privilege_type||' ON '||d.kind||' TO '\n        ||CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END\n        ||CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END,d.target\n    FROM defaults d,LATERAL aclexplode(d.acl) a\n) SELECT sql,target FROM statements ORDER BY ordinal,sql", []),
        ["migration.object_targets"] = new("migration.object_targets", "WITH objects AS (\n    SELECT 'SCHEMA '||quote_ident(nspname) AS target,nspacl AS acl,nspowner AS owner\n    FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname<>'information_schema'\n    UNION ALL\n    SELECT CASE WHEN c.relkind='S' THEN 'SEQUENCE ' ELSE 'TABLE ' END||format('%I.%I',n.nspname,c.relname),c.relacl,c.relowner\n    FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema' AND c.relkind IN ('r','p','v','m','f','S')\n    UNION ALL\n    SELECT CASE WHEN p.prokind='p' THEN 'PROCEDURE ' ELSE 'FUNCTION ' END||format('%I.%I(%s)',n.nspname,p.proname,pg_get_function_identity_arguments(p.oid)),p.proacl,p.proowner\n    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'\n    UNION ALL\n    SELECT 'TYPE '||format('%I.%I',n.nspname,t.typname),t.typacl,t.typowner\n    FROM pg_type t JOIN pg_namespace n ON n.oid=t.typnamespace\n    WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'\n) SELECT target,'' FROM objects", []),
        ["migration.reset_application_schema"] = new("migration.reset_application_schema", "DROP SCHEMA IF EXISTS app CASCADE", []),
        ["migration.retired_databases"] = new("migration.retired_databases", "SELECT datname, '' FROM pg_database WHERE datname ~ '^laplace_retired_[0-9a-f]{32}$' ORDER BY datname", []),
        ["migration.schema_owner"] = new("migration.schema_owner", "SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname=$1", ["text"]),
        ["owner.find_binding"] = new("owner.find_binding", "SELECT user_id FROM app.external_identities WHERE provider=$1 AND issuer=$2 AND subject=$3", ["text", "text", "text"]),
        ["owner.find_bindings_batch"] = new("owner.find_bindings_batch", "SELECT u.ord::int4, e.user_id, r.role FROM unnest($1,$2,$3) WITH ORDINALITY AS u(provider,issuer,subject,ord) LEFT JOIN app.external_identities e ON e.provider=u.provider AND e.issuer=u.issuer AND e.subject=u.subject LEFT JOIN app.platform_roles r ON r.user_id=e.user_id ORDER BY u.ord", ["text[]", "text[]", "text[]"]),
        ["owner.get_role"] = new("owner.get_role", "SELECT role FROM app.platform_roles WHERE user_id=$1", ["uuid"]),
        ["owner.grant_administrator"] = new("owner.grant_administrator", "WITH granted AS (INSERT INTO app.platform_roles(user_id,role) VALUES($1,'administrator') ON CONFLICT(user_id) DO UPDATE SET role=excluded.role,updated_at=now() RETURNING user_id) INSERT INTO app.platform_role_events(user_id,actor,previous_role,role) SELECT user_id,'installation-owner',$2,'administrator' FROM granted", ["uuid", "text"]),
        ["owner.grant_administrators_batch"] = new("owner.grant_administrators_batch", "WITH input AS (SELECT u.user_id, u.prev_role FROM unnest($1,$2) AS u(user_id,prev_role)), granted AS (INSERT INTO app.platform_roles(user_id,role) SELECT user_id,'administrator' FROM input ON CONFLICT(user_id) DO UPDATE SET role=excluded.role,updated_at=now() RETURNING user_id) INSERT INTO app.platform_role_events(user_id,actor,previous_role,role) SELECT g.user_id,'installation-owner',i.prev_role,'administrator' FROM granted g JOIN input i USING(user_id)", ["uuid[]", "text[]"]),
        ["owner.is_binding_for_user"] = new("owner.is_binding_for_user", "SELECT EXISTS(SELECT 1 FROM app.external_identities WHERE user_id=$1 AND provider=$2 AND issuer=$3 AND subject=$4)", ["uuid", "text", "text", "text"]),
        ["owner.is_event_owner"] = new("owner.is_event_owner", "SELECT EXISTS(SELECT 1 FROM app.platform_role_events WHERE user_id=$1 AND actor='installation-owner' AND role='administrator')", ["uuid"]),
        ["owner.is_owner_batch"] = new("owner.is_owner_batch", "SELECT EXISTS(SELECT 1 FROM unnest($2,$3,$4) AS u(provider,issuer,subject) JOIN app.external_identities e ON e.user_id=$1 AND e.provider=u.provider AND e.issuer=u.issuer AND e.subject=u.subject) OR EXISTS(SELECT 1 FROM app.platform_role_events WHERE user_id=$1 AND actor='installation-owner' AND role='administrator')", ["uuid", "text[]", "text[]", "text[]"]),
        ["owner.list_event_owners"] = new("owner.list_event_owners", "SELECT DISTINCT user_id FROM app.platform_role_events WHERE actor='installation-owner' AND role='administrator'", []),
        ["owner.list_owner_users_batch"] = new("owner.list_owner_users_batch", "SELECT e.user_id FROM unnest($1,$2,$3) AS u(provider,issuer,subject) JOIN app.external_identities e ON e.provider=u.provider AND e.issuer=u.issuer AND e.subject=u.subject UNION SELECT user_id FROM app.platform_role_events WHERE actor='installation-owner' AND role='administrator'", ["text[]", "text[]", "text[]"]),
        ["owner.lock_platform_roles"] = new("owner.lock_platform_roles", "LOCK TABLE app.platform_roles IN SHARE ROW EXCLUSIVE MODE", []),
        ["owner.provision"] = new("owner.provision", "WITH person AS (INSERT INTO app.users(user_id,display_name,email) VALUES($1,$2,$3) RETURNING user_id), workspace AS (INSERT INTO app.tenants(tenant_id,display_name,kind) VALUES($4,$5,'personal') RETURNING tenant_id), binding AS (INSERT INTO app.external_identities(identity_id,user_id,provider,issuer,subject,email,last_login_at) SELECT $6,user_id,$7,$8,$9,$3,$10 FROM person RETURNING user_id) INSERT INTO app.tenant_memberships(tenant_id,user_id,role) SELECT workspace.tenant_id,binding.user_id,'owner' FROM workspace CROSS JOIN binding", ["uuid", "text", "text", "text", "text", "uuid", "text", "text", "text", "timestamptz"]),
        ["owner.set_read_only"] = new("owner.set_read_only", "SET TRANSACTION READ ONLY", []),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static NativeSqlQuery Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Queries.TryGetValue(name, out var query)) return query;
        throw new ArgumentException($"Unknown native SQL query '{name}'.", nameof(name));
    }
    // Emits the cluster GUC set as ALTER SYSTEM statements. Machine-derived values come
    // from PostgresResourcePlan (CPU/memory topology); workload policy is the literal
    // settings below. The output is piped to psql.
    public static void EmitPgTuning(TextWriter w)
    {
        var pg = PostgresResourcePlan.Current;

        // shared_buffers, effective_cache_size, temp_buffers and wal_buffers are stored in
        // 8 kB blocks; a value that is not a block multiple is rounded by PostgreSQL and the
        // live setting would not equal the emitted one. Floor to whole blocks so the value
        // stays within the planned budget.
        static long Blocks(long bytes) => (bytes >> 10) & ~7L;

        long sharedKb = Blocks(pg.SharedBuffersBytes);
        long walBuffersKb = Blocks(pg.SharedBuffersBytes / 32);
        long cacheKb = Blocks(pg.EffectiveCacheSizeBytes);
        long maintKb = pg.MaintenanceWorkMemBytes >> 10;   // kB units, not blocks
        long workKb = pg.WorkMemBytes >> 10;               // kB units
        long tempKb = Blocks(pg.TempBuffersBytes);
        long autovacKb = pg.AutovacuumWorkMemBytes >> 10;  // kB units

        // io_workers hold asynchronous reads outstanding under io_method = worker; they
        // allocate no work_mem and do no compute, so they are sized from logical issuers,
        // not from the parallel-query gather count.
        int ioWorkers = pg.IoWorkers;

        // max_worker_processes is the shared pool drawn on by parallel query and the
        // io_worker pool: the compute pool plus the I/O workers.
        int workers = pg.MaxWorkerProcesses;

        // Machine-derived (RAM + P/E topology).
        w.WriteLine($"ALTER SYSTEM SET shared_buffers = '{sharedKb}kB';");
        w.WriteLine($"ALTER SYSTEM SET effective_cache_size = '{cacheKb}kB';");
        w.WriteLine($"ALTER SYSTEM SET maintenance_work_mem = '{maintKb}kB';");
        w.WriteLine($"ALTER SYSTEM SET work_mem = '{workKb}kB';");
        // wal_buffers = shared_buffers/32 without PostgreSQL's one-segment cap: parallel
        // apply connections fill a 16 MB buffer quickly, and a full buffer forces backends
        // to write WAL themselves.
        w.WriteLine($"ALTER SYSTEM SET wal_buffers = '{walBuffersKb}kB';");
        w.WriteLine($"ALTER SYSTEM SET max_worker_processes = {workers};");
        w.WriteLine($"ALTER SYSTEM SET max_parallel_workers = {pg.MaxParallelWorkers};");
        w.WriteLine($"ALTER SYSTEM SET max_parallel_workers_per_gather = {pg.MaxParallelWorkersPerGather};");
        w.WriteLine($"ALTER SYSTEM SET max_parallel_maintenance_workers = {pg.MaxParallelMaintenanceWorkers};");
        w.WriteLine($"ALTER SYSTEM SET io_workers = {ioWorkers};");
        w.WriteLine($"ALTER SYSTEM SET autovacuum_max_workers = {pg.AutovacuumWorkers};");

        // Workload policy, machine-independent (durability/checkpoint/IO shape).
        // Aligned with Laplace-Operations/tune-pg.{sh,ps1}.
        w.WriteLine("ALTER SYSTEM SET synchronous_commit = on;");
        // wal_compression is not emitted: this generator has no connection to probe the
        // available codecs, and pg_apply_wal_compression (scripts/pg-machine-tuning.sh)
        // picks lz4 > zstd > pglz from the binary.
        w.WriteLine("ALTER SYSTEM SET checkpoint_timeout = '30min';");
        w.WriteLine("ALTER SYSTEM SET checkpoint_completion_target = 0.9;");
        // Forced checkpoints re-arm full-page images, turning row-sized fold updates into
        // page-sized WAL; max_wal_size bounds how often volume forces one.
        w.WriteLine("ALTER SYSTEM SET max_wal_size = '16GB';");
        w.WriteLine("ALTER SYSTEM SET min_wal_size = '1GB';");
        // Each backend is a process with its own perfcache mapping; the connection count is
        // part of the memory plan.
        w.WriteLine($"ALTER SYSTEM SET max_connections = {pg.MaxConnections};");
        w.WriteLine($"ALTER SYSTEM SET superuser_reserved_connections = {pg.ReservedConnections};");
        // The partitioned substrate has hundreds of leaves plus their indexes and toast, so
        // one CREATE EXTENSION or COPY-to-parent transaction locks hundreds of objects, and
        // several run at once. max_locks_per_transaction sizes a shared lock table of
        // max_locks_per_transaction × max_connections slots, not a per-transaction ceiling.
        w.WriteLine("ALTER SYSTEM SET max_locks_per_transaction = 1024;");
        w.WriteLine("ALTER SYSTEM SET hash_mem_multiplier = 1.0;");
        w.WriteLine($"ALTER SYSTEM SET temp_buffers = '{tempKb}kB';");
        w.WriteLine($"ALTER SYSTEM SET autovacuum_work_mem = '{autovacKb}kB';");
        // Queue-depth requests follow the live I/O issuer pool. The previous fixed 64
        // merely mirrored one host's io_max_concurrency and silently capped larger hosts.
        w.WriteLine($"ALTER SYSTEM SET effective_io_concurrency = {pg.IoConcurrency};");
        w.WriteLine($"ALTER SYSTEM SET maintenance_io_concurrency = {pg.IoConcurrency};");
        w.WriteLine("ALTER SYSTEM SET random_page_cost = 1.1;");
        w.WriteLine("ALTER SYSTEM SET autovacuum_vacuum_cost_delay = '2ms';");
        w.WriteLine("ALTER SYSTEM SET autovacuum_vacuum_cost_limit = 2000;");
        w.WriteLine("ALTER SYSTEM SET shared_preload_libraries = 'pg_stat_statements,auto_explain';");
        // huge_pages = try: huge pages accelerate when available but are never a start
        // prerequisite.
        w.WriteLine("ALTER SYSTEM SET huge_pages = try;");
        w.WriteLine("ALTER SYSTEM SET io_method = worker;");

        // Statement-level profiling via pg_stat_statements.
        //
        // shared_preload_libraries is GUC_LIST_QUOTE: each library must be its own literal.
        // A single 'a,b' literal is stored as one quoted element and the postmaster cannot
        // start. pg_file_settings shows how the file parses without a restart:
        //   SELECT setting, error FROM pg_file_settings WHERE name='shared_preload_libraries'
        // The correct form reads back as [laplace_substrate, pg_stat_statements]; applied=false
        // is expected until the postmaster restarts.
        //
        // laplace stays first: the extension image is pinned in the postmaster and
        // the perfcache blobs are mapped at preload.
        w.WriteLine("ALTER SYSTEM SET shared_preload_libraries = 'laplace', 'pg_stat_statements';");
        w.WriteLine("ALTER SYSTEM SET pg_stat_statements.track = 'all';");
        w.WriteLine("ALTER SYSTEM SET pg_stat_statements.max = 10000;");
        // Planning time separately from execution. MaxAutoPrepare is zero and hot typed
        // reads/probes/folds prepare explicitly, so planning time exposes a missed
        // preparation site or an invalidated dependent plan.
        w.WriteLine("ALTER SYSTEM SET pg_stat_statements.track_planning = on;");
        w.WriteLine("SELECT pg_reload_conf();");
    }

    public static class BrowseReads
    {
        public const string Leaderboard =
            """
            SELECT encode(id, 'hex'),
                   coalesce(label, encode(id, 'hex')),
                   tier,
                   confidence,
                   rating,
                   deviation,
                   matches,
                   coalesce(parts_json, '[]')
            FROM public.laplace_leaderboard(NULL::int4[], $2::int4, $1::int4, 1::bigint, 160, $3::text, $4::smallint, $5::boolean)
            """;

        public const string HighwayDivisions =
            """
            SELECT division,
                   description,
                   bank_name,
                   slot_count,
                   CASE WHEN entity_id IS NULL THEN NULL ELSE encode(entity_id, 'hex') END,
                   entity_label,
                   present,
                   claim_count
            FROM public.laplace_highway_divisions($1::text, $2::int4, $3::int4, 160)
            """;
    }

    public static class ClaimStanding
    {
        public const string Standing =
            """
            SELECT public.blake3_send(s.claim),
                   s.rating,
                   s.deviation,
                   s.matches,
                   public.laplace_confidence(s.rating, s.deviation, 2)
            FROM public.laplace_standings(ARRAY[
                CASE WHEN coalesce($3, '') = ''
                    THEN public.laplace_compose(ARRAY[public.laplace_text_id($1), public.laplace_text_id($2)])
                    ELSE public.laplace_compose(ARRAY[public.laplace_text_id($1), public.laplace_text_id($2), public.laplace_text_id($3)])
                END
            ]) s
            """;

        public const string Labels =
            """
            SELECT public.blake3_send(x.id), public.laplace_text(x.id)
            FROM (SELECT public.laplace_text_id($1) AS id) x
            """;
    }

    public static class Maintenance
    {
        public const string ResolveSubstrateTable =
            """
            SELECT c.oid::regclass::text
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('public', 'ops', 'stage', 'app')
              AND c.relkind IN ('r', 'p', 'm')
              AND (c.relname = $1 OR (n.nspname || '.' || c.relname) = $1)
            ORDER BY CASE n.nspname WHEN 'public' THEN 0 WHEN 'ops' THEN 1 WHEN 'stage' THEN 2 ELSE 3 END
            LIMIT 1
            """;
    }

    public static class Content
    {
        public const string FacetTypeLabels = "SELECT public.laplace_label_array($1::bytea[], true)";

        public const string EntityPhysicalities =
            """
            SELECT p.tier, f.x, f.y, f.z, f.m, f.radius, public.laplace_path_length(p.path)
            FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) p
            CROSS JOIN public.laplace_entity_facets(ARRAY[$1::bytea], 0) f
            WHERE f.present AND f.x IS NOT NULL
            ORDER BY p.tier
            """;

        public const string BranchParents =
            """
            SELECT encode(public.blake3_send(entity), 'hex')
            FROM public.laplace_above(ARRAY[public.blake3_from_bytea($1)], 1, $2)
                 WITH ORDINALITY AS a
            ORDER BY a.ordinality OFFSET $3
            """;

        public const string BranchShapes =
            """
            SELECT encode(public.blake3_send(entity),'hex'), max(tier),
                   max(public.laplace_path_length(path)),
                   bool_or(public.laplace_path_has_roles(path, (1 << 4)::smallint)) -- LP_SAID_METADATA
            FROM public.laplace_physicalities(
                ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS id))
            GROUP BY entity
            """;

        public const string BranchLabels =
            """
            SELECT left(label, 128)
            FROM unnest(public.laplace_label_array($1::bytea[], true)) WITH ORDINALITY AS l(label, ord)
            ORDER BY ord
            """;

        public const string PreviewLabels =
            """
            SELECT label
            FROM unnest(public.laplace_preview_labels($1::bytea[], $2)) WITH ORDINALITY AS l(label, ord)
            ORDER BY ord
            """;

        public const string BranchFileNames =
            """
            SELECT encode(public.blake3_send(entity),'hex'), pathname
            FROM public.laplace_file_metadata(
                ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS id))
            WHERE is_file AND pathname <> ''
            """;

        public const string PathVertices =
            """
            SELECT p.tier, public.ST_AsEWKB(p.path)
            FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) p
            ORDER BY p.tier
            """;

        public const string Trajectory =
            """
            SELECT ordinal, encode(child_id, 'hex'), coalesce(child_label, encode(child_id, 'hex')),
                   run_length, flags, carrier_x, carrier_y, carrier_z, carrier_m,
                   coord_x, coord_y, coord_z, coord_m, radius
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;

        public const string ConstellationSample =
            """
            SELECT ord,
                   encode(public.blake3_send(id), 'hex'),
                   0::smallint,
                   x, y, z, m, radius, path_len,
                   lpad(to_hex(hilbert), 16, '0')
            FROM public.laplace_constellation_sample(greatest(1, $1))
            """;

        public const string Constituents =
            """
            SELECT ordinal,
                   encode(child_id, 'hex'),
                   run_length,
                   flags,
                   coalesce(child_label, encode(child_id, 'hex'))
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;

        public const string PackedTrajectoryVertices =
            """
            SELECT ordinal,
                   carrier_x,
                   carrier_y,
                   carrier_z,
                   carrier_m,
                   encode(child_id, 'hex'),
                   run_length,
                   flags
            FROM public.laplace_trajectory_vertices($1::bytea, 0)
            ORDER BY ordinal
            """;

        public const string RealizedTrajectoryVertices =
            """
            SELECT ordinal,
                   coord_x,
                   coord_y,
                   coord_z,
                   coord_m,
                   encode(child_id, 'hex'),
                   coalesce(child_label, encode(child_id, 'hex')),
                   radius
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;
    }

    public static class Conversation
    {
        public const string ConverseIntent =
            """
            SELECT reply, eff_mu, witnesses
            FROM public.laplace_converse_intent(
                $1::text, $2::bytea, $3::bytea, $4::text, $5::int4[], $6::text, $7::bytea[],
                $8::int4, $9::int4, $10::int4, $11::boolean, $12::boolean, $13::text)
            """;

        public const string Completions =
            """
            SELECT encode(c.id, 'hex'),
                   repeat('0', 32),
                   c.total_times::numeric,
                   c.total_paths,
                   c.label
            FROM public.laplace_completions($1::text, $2::int4) c
            """;

        public const string ExplainTraceSteps =
            """
            SELECT w.hops,
                   w.path_hex,
                   w.claim_hex,
                   encode(w.entity_id, 'hex'),
                   coalesce(w.entity_label, encode(w.entity_id, 'hex')),
                   w.confidence::numeric,
                   w.cost::numeric,
                   w.witnesses
            FROM public.laplace_walk_trace($1::text, NULL::text, NULL::text, $2, $3, $4) w
            """;

        public const string WalkBranches =
            """
            SELECT w.hops,
                   w.chain_text,
                   w.confidence::numeric,
                   w.cost::numeric,
                   w.witnesses
            FROM public.laplace_walk_trace($1::text, $2::text, $3::text, $4, $5, $6) w
            """;

        public const string QueryShapes =
            """
            SELECT to_regprocedure('public.laplace_converse_intent(text,bytea,bytea,text,integer[],text,bytea[],integer,integer,integer,boolean,boolean,text)') IS NOT NULL,
                   to_regprocedure('public.laplace_neighbors4d(bytea,double precision,double precision,double precision,double precision,double precision[],integer,integer,double precision,integer)') IS NOT NULL,
                   to_regprocedure('public.laplace_walk_continuations(bytea,integer,integer,double precision,integer,bigint)') IS NOT NULL
            """;

        public const string RelationBands =
            """
            SELECT band, name, rank::float8, relation_types, consensus_rows
            FROM public.laplace_relation_bands()
            ORDER BY band ASC
            """;

        public const string WalkContinuations =
            """
            SELECT w.reply, w.times::numeric, w.paths
            FROM public.laplace_walk_continuations($1::bytea, $2::int4, $3::int4, $4::float8, $5::int4, $6::int8) w
            """;
    }

    public static class Substrate
    {
        public const string SalientFacts =
            """
            SELECT relation_label,
                   object_label,
                   confidence::numeric,
                   witnesses
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, greatest(0, $2), $3, false, 160)
            """;

        public const string EntityRecord =
            """
            SELECT confirmed, contested, refuted, thin
            FROM public.laplace_entity_record($1::bytea)
            """;

        public const string Contrast =
            """
            SELECT holder,
                   relation_label,
                   fact_label,
                   confidence::numeric
            FROM public.laplace_matchup_contrast($1::bytea, $2::bytea, greatest(0, $3), 160)
            """;

        public const string RelationSummary =
            """
            SELECT relation,
                   plane,
                   confidence::numeric,
                   matches,
                   geodesic,
                   verdict
            FROM public.laplace_relation_summary($1::bytea, $2::bytea, 160)
            """;

        public const string ConsensusOutLabeled =
            """
            SELECT relation_label,
                   object_label,
                   encode(object_id, 'hex'),
                   confidence::numeric,
                   witnesses,
                   encode(claim_id, 'hex')
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, $2, true, false, 160)
            """;

        public const string ConsensusInLabeled =
            """
            SELECT encode(subject_id, 'hex'),
                   relation_label,
                   subject_label,
                   confidence::numeric,
                   witnesses,
                   encode(claim_id, 'hex')
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 2::smallint, $2, true, false, 160)
            """;

        public const string TopRelations =
            """
            SELECT l.parts_json, l.confidence::numeric, l.witnesses
            FROM public.laplace_leaderboard(ARRAY[1, 2, 3, 4], greatest(1, $1), 0, 1::bigint, 160, NULL, NULL::smallint, false) l
            ORDER BY l.confidence DESC, l.witnesses DESC
            """;

        public const string SourceAttribution =
            """
            SELECT encode(public.blake3_send(a.source_id), 'hex'),
                   a.share_bp,
                   a.games,
                   a.fisher_weight
            FROM public.laplace_source_attribution(
                ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($1::bytea[]) AS x),
                ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($2::bytea[]) AS y)) a
            WHERE a.share_bp > 0
            ORDER BY a.share_bp DESC, a.source_id ASC
            """;

        public const string SourceAttributionByScope =
            """
            SELECT encode(public.blake3_send(s.source_id), 'hex'),
                   s.share_bp,
                   s.games,
                   s.fisher_weight
            FROM (
                SELECT ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($1::bytea[]) AS y) AS ids
            ) sc,
            public.laplace_source_attribution(
                ARRAY(
                    SELECT DISTINCT cs.claim
                    FROM public.laplace_contained_series(sc.ids) cs
                    WHERE cs.claim IS NOT NULL AND cs.games > 0
                ),
                sc.ids) s
            WHERE s.share_bp > 0
            ORDER BY s.share_bp DESC, s.source_id ASC
            """;

        public const string ConstituentsPair =
            """
            SELECT encode(public.blake3_send(entity), 'hex'), ordinal,
                   encode(public.blake3_send(child), 'hex'), run_length, flags
            FROM public.laplace_constituents(ARRAY[public.blake3_from_bytea($1), public.blake3_from_bytea($2)])
            ORDER BY entity, ordinal
            """;

        public const string ClaimStandingSummary =
            """
            SELECT s.rating, s.deviation, s.matches,
                   public.laplace_confidence(s.rating, s.deviation, 2::double precision)
            FROM public.laplace_standings(ARRAY[public.blake3_from_bytea($1)]) s
            LIMIT 1
            """;

        public const string RealizeUtf8Bytes = "SELECT pg_catalog.textsend(public.laplace_text(public.blake3_from_bytea($1)))";

        public const string NamedWitnessIds =
            """
            SELECT witness::text, coalesce(name, '')
            FROM public.laplace_witnesses_named()
            ORDER BY readings DESC NULLS LAST, witness
            LIMIT greatest(0, $1)
            """;

        public const string PromptLanguages =
            """
            SELECT language, score
            FROM public.laplace_prompt_languages($1::text, greatest(1, $2))
            """;
    }

    public static class Evidence
    {
        public const string EvidenceCount =
            """
            SELECT count(*)::bigint
            FROM public.laplace_claim_testimony_labeled(ARRAY[$1::bytea], 0::smallint, -1, false, 0)
            """;

        public const string EvidenceSeriesReceipt =
            """
            SELECT encode(claim_id, 'hex'),
                   CASE WHEN relation_id IS NULL THEN NULL ELSE encode(relation_id, 'hex') END,
                   encode(peer_id, 'hex'),
                   coalesce(relation_label, 'related'),
                   coalesce(peer_label, encode(peer_id, 'hex')),
                   confidence::numeric,
                   encode(source_id, 'hex'),
                   coalesce(source_label, encode(source_id, 'hex')),
                   games,
                   tokens,
                   score,
                   trust,
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   position_val
            FROM public.laplace_claim_testimony_labeled(
                ARRAY[$1::bytea],
                $3::smallint,
                $2,
                false,
                160)
            """;

        public const string ClaimSpidersByClaims =
            """
            SELECT encode(claim_id, 'hex'),
                   encode(source_id, 'hex'),
                   coalesce(source_label, encode(source_id, 'hex')),
                   trust,
                   games,
                   score,
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   position_val
            FROM public.laplace_claim_testimony_labeled($1::bytea[], 0::smallint, $2, true, 0)
            """;

        public const string EvidenceCountsBatch =
            """
            SELECT u.ord::bigint, coalesce(t.cnt, 0)::bigint
            FROM unnest($1::bytea[]) WITH ORDINALITY AS u(raw_id, ord)
            LEFT JOIN (
                SELECT ordinal, count(*)::bigint AS cnt
                FROM public.laplace_claim_testimony_labeled($1::bytea[], 0::smallint, -1, false, 0)
                GROUP BY ordinal
            ) t ON t.ordinal = u.ord
            ORDER BY u.ord
            """;

        public const string AttestationsOutBatch =
            """
            SELECT ordinal,
                   coalesce(encode(relation_id, 'hex'), repeat('0', 32)),
                   encode(peer_id, 'hex'),
                   encode(source_id, 'hex'),
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   outcome,
                   round(games)::bigint
            FROM public.laplace_claim_testimony_labeled($1::bytea[], 1::smallint, greatest(1, $2), false, 0)
            ORDER BY ordinal, games DESC NULLS LAST
            """;

        public const string EvidenceForTarget =
            """
            SELECT f.id,
                   coalesce(f.label, encode(f.id, 'hex')),
                   CASE WHEN c.relation_id IS NULL THEN NULL ELSE encode(c.relation_id, 'hex') END,
                   c.relation_label,
                   CASE WHEN c.object_id IS NULL THEN NULL ELSE encode(c.object_id, 'hex') END,
                   c.object_label,
                   c.sources_csv,
                   c.witnesses,
                   c.confidence::numeric,
                   encode(c.claim_id, 'hex')
            FROM public.laplace_entity_facets(ARRAY[coalesce(public.laplace_resolve_ref($2), $1)], 160) f
            LEFT JOIN LATERAL public.laplace_entity_claims(ARRAY[f.id], 1::smallint, greatest(1, $3), false, true, 160) c ON true
            WHERE f.present
            ORDER BY coalesce(c.confidence, -1e9) DESC NULLS LAST, c.claim_id
            LIMIT greatest(1, $3)
            """;
    }

    public static class Explore
    {
        private const string EmbeddingRef = "coalesce(public.laplace_resolve_ref($1), public.blake3_send(public.laplace_text_id($1)))";

        public const string EntityFacetsDetail =
            """
            SELECT f.present,
                   f.tier,
                   f.entity_mask,
                   f.path_mask::text,
                   f.category,
                   f.highway_list,
                   f.highway_say,
                   f.banks_json,
                   coalesce(f.label, encode(f.id, 'hex')),
                   f.hilbert,
                   f.x, f.y, f.z, f.m,
                   f.radius,
                   f.path_len,
                   f.rating,
                   f.deviation,
                   f.confidence,
                   f.matches,
                   f.witnesses,
                   f.parts_json
            FROM public.laplace_entity_facets(ARRAY[$1::bytea], 160) f
            """;

        public const string EntityAdjacency =
            """
            SELECT direction,
                   encode(peer_id, 'hex'),
                   coalesce(peer_label, encode(peer_id, 'hex')),
                   occurrences,
                   paths
            FROM public.laplace_entity_adjacency($1::bytea, greatest(1, $2), 160)
            """;

        public const string EntityCooccurrence =
            """
            SELECT encode(peer_id, 'hex'),
                   coalesce(peer_label, encode(peer_id, 'hex')),
                   co_paths,
                   salience, paths_examined, paths_total, radius_clipped, truncated
            FROM public.laplace_entity_cooccurrence_page($1::bytea, greatest(1, $2), 160)
            """;

        public const string MeshPosition =
            """
            SELECT dir,
                   encode(id_raw, 'hex'),
                   coalesce(label, encode(id_raw, 'hex')),
                   coalesce(relation, ''),
                   hub_type,
                   confidence::numeric,
                   witnesses
            FROM public.laplace_entity_mesh($1::bytea, greatest(1, $2), greatest(1, $3), 160)
            """;

        public const string ExploreResolve =
            """
            SELECT f.id,
                   coalesce(f.label, coalesce($2, encode(f.id, 'hex'))),
                   CASE WHEN $2 IS NULL THEN 'id' ELSE 'surface' END,
                   f.present
            FROM public.laplace_entity_facets(ARRAY[coalesce(public.laplace_resolve_ref($2), $1)], 160) f
            """;

        public const string ExploreAnchorNeighbors =
            """
            SELECT axis,
                   encode(neighbor_id, 'hex'),
                   label,
                   tier,
                   geodesic,
                   frechet
            FROM public.laplace_neighbors4d(
                NULL::bytea, $1, $2, $3, $4, $5::float8[],
                greatest(1, $6), greatest(1, $7), $8, 160)
            """;

        public const string WitnessedWords =
            """
            SELECT u.s,
                   encode(f.id, 'hex'),
                   greatest(1, coalesce(f.matches, 1))::bigint
            FROM unnest($1::text[]) WITH ORDINALITY AS u(s, ord)
            JOIN public.laplace_entity_facets(
                ARRAY(SELECT public.blake3_send(public.laplace_text_id(x)) FROM unnest($1::text[]) AS x),
                0) f ON f.ordinal = u.ord
            WHERE f.present
            """;

        public const string StructuralNeighbors =
            """
            SELECT encode(neighbor_id, 'hex'),
                   label,
                   geodesic,
                   frechet,
                   x, y, z, m, radius
            FROM public.laplace_neighbors4d($1::bytea, NULL, NULL, NULL, NULL, NULL, greatest(1, $2), greatest(1, $2), 1e9, 160)
            """;

        public const string Containers =
            """
            SELECT encode(entity_id, 'hex'),
                   tier,
                   category,
                   hop_count,
                   coalesce(label, encode(entity_id, 'hex')),
                   total_count,
                   CASE WHEN source_id IS NULL THEN NULL ELSE encode(source_id, 'hex') END,
                   source_label
            FROM public.laplace_entity_containers($1::bytea, greatest(1, $2), greatest(1, $3), greatest(0, $4), 160)
            """;

        public const string ResolveSalientWord =
            """
            SELECT r.id, r.label, sc.salience, sc.info_bits
            FROM public.laplace_resolve_refs($1, $2) r
            JOIN public.laplace_salience(ARRAY(SELECT public.blake3_from_bytea(u) FROM unnest($1::bytea[]) u)) sc
              ON sc.id = public.blake3_from_bytea(r.id)
            WHERE r.present
            ORDER BY sc.salience DESC, sc.info_bits DESC, r.ordinal
            LIMIT 1
            """;

        public const string CompareShapeCurves =
            """
            SELECT p.side, p.ordinal, p.x, p.y, p.z, p.m,
                   p.frechet, p.dtw, p.hausdorff, p.child, p.child_label,
                   f.tier, f.x, f.y, f.z, f.m, f.radius, f.hilbert::text
            FROM public.laplace_compare_curves4d($1::bytea, $2::bytea, 160) p
            LEFT JOIN public.laplace_entity_facets(ARRAY[$1::bytea,$2::bytea],0) f
              ON p.ordinal=1 AND f.ordinal=p.side
            ORDER BY p.side, p.ordinal
            """;

        public const string EmbeddingFacet =
            $"""
            SELECT 0, 0::bigint, f.id, f.x, f.y, f.z, f.m, f.radius,
                   greatest(f.path_len, 1), NULL::text, NULL::text, NULL::numeric, NULL::bigint
            FROM public.laplace_entity_facets(ARRAY[{EmbeddingRef}], 0) f
            WHERE f.present AND f.x IS NOT NULL
            """;

        public const string EmbeddingWithMeaning =
            $"""
            {EmbeddingFacet}
            UNION ALL
            (SELECT 1, row_number() OVER (ORDER BY public.laplace_confidence(rf.rating, rf.deviation) DESC,
                                                   rf.claim, rf.occ),
                    rf.target, NULL, NULL, NULL, NULL, NULL, NULL,
                    rf.relation_label, rf.target_label,
                    public.laplace_confidence(rf.rating, rf.deviation)::numeric, rf.witnesses
             FROM public.laplace_response_field(ARRAY[{EmbeddingRef}] || $3::bytea[], $2, 1, 0, 160) rf
             WHERE rf.route = 0 AND rf.claim IS NOT NULL AND rf.witnesses > 0
             ORDER BY 2 LIMIT $2)
            ORDER BY 1, 2
            """;

        public const string ExploreWeb =
            """
            SELECT encode(source_id, 'hex'),
                   encode(type_id, 'hex'),
                   encode(object_id, 'hex'),
                   hop,
                   confidence::numeric,
                   witnesses,
                   complete_weight,
                   refuted
            FROM public.laplace_entity_web($1::bytea, $2, $3, $4)
            """;

        public const string ExploreInducedEdges =
            """
            SELECT encode(source_id, 'hex'),
                   encode(type_id, 'hex'),
                   encode(object_id, 'hex'),
                   rating::numeric,
                   deviation::numeric,
                   volatility::numeric,
                   confidence::numeric,
                   witnesses,
                   complete_weight,
                   refuted
            FROM public.laplace_induced_edges($1::bytea[], 32)
            """;

        public const string LabelsFast =
            """
            SELECT encode(f.id, 'hex'),
                   f.label,
                   f.tier
            FROM public.laplace_entity_facets(array_remove($1::bytea[], NULL), 160) f
            """;
    }

    public static class ForwardTrace
    {
        public const string ForwardTraceSteps =
            """
            SELECT step,
                   entity_id_hex,
                   entity_label,
                   stride_used,
                   root_id_hex,
                   candidate_count,
                   ordered_context_count,
                   proposal_channel_count,
                   exact_channel_count,
                   sequence_occurrences,
                   covered_occurrences,
                   relation_families,
                   opposed_occurrences,
                   support_anchor_id_hex,
                   support_anchor_label,
                   support_relation_id_hex,
                   support_relation_label,
                   support_outbound,
                   support_rating,
                   support_rd,
                   support_witnesses,
                   support_sources,
                   support_contexts,
                   declared_result,
                   event,
                   routing_round
            FROM public.laplace_forward_trace($1::text, $2::int4, $3::int4, $4::float8, $5::int4, $6::int4, $7::int4)
            """;
    }

    public static class Graph
    {
        public const string GraphWalk =
            """
            SELECT source_id::text, target_id::text, source_hop, target_hop, kind,
                   ordinal, run_length, said, claim_id::text, predicate_id::text,
                   rating::numeric, deviation::numeric, volatility::numeric, matches,
                   witnesses, confidence::numeric, complete_weight, refuted, truncated
            FROM public.laplace_graph_walk(public.blake3_from_bytea($1), $2, $3, $4)
            """;

        public const string GraphWalkFiltered =
            """
            SELECT source_id::text, target_id::text, source_hop, target_hop, kind,
                   ordinal, run_length, said, claim_id::text, predicate_id::text,
                   rating::numeric, deviation::numeric, volatility::numeric, matches,
                   witnesses, confidence::numeric, complete_weight, refuted, truncated
            FROM public.laplace_graph_walk(
                public.blake3_from_bytea($1), $2, $3, $4,
                $5::text[], $6::smallint, $7::smallint, $8::bigint)
            """;

        public const string GraphPoints =
            """
            SELECT id::text, tier, x, y, z, m FROM public.laplace_entity_coords(
                ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS id))
            """;
    }

    public static class Inventory
    {
        public const string SubstratePulse =
            """
            SELECT coalesce((est.j->>'entities')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.entity'::regclass))::bigint,
                   coalesce((est.j->>'attestations')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.attestation'::regclass))::bigint,
                   coalesce((est.j->>'consensus')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.consensus'::regclass))::bigint,
                   coalesce((est.j->>'physicalities')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.physicality'::regclass))::bigint
            FROM (SELECT public.laplace_estate_summary(false) AS j) est
            """;

        public const string PerfcacheReceiptHex = "SELECT public.laplace_fingerprint()";

        public const string SourceRoster =
            """
            SELECT encode(subject_id, 'hex'),
                   coalesce(subject_label, ''),
                   relation_label,
                   encode(object_id, 'hex'),
                   coalesce(object_label, ''),
                   observations
            FROM public.laplace_source_roster($1::bytea, greatest(0, $2))
            """;

        public const string SubstrateCounts =
            """
            SELECT kv.key, (kv.value::text)::bigint
            FROM (SELECT public.laplace_estate_summary(false) AS j) est,
                 jsonb_each(est.j) AS kv(key, value)
            WHERE jsonb_typeof(kv.value) = 'number'
            ORDER BY kv.key
            """;

        public const string ConsensusStatsExact =
            """
            SELECT attestations,
                   consensus,
                   CASE WHEN dedup_ratio IS NOT NULL THEN round(dedup_ratio::numeric, 2) ELSE NULL END,
                   avg_matches::numeric,
                   max_matches
            FROM public.laplace_consensus_stats()
            """;

        public const string ConsensusStatsApprox =
            """
            SELECT (est.j->>'attestations')::bigint AS ev,
                   coalesce((est.j->>'consensus')::bigint, 0)::bigint AS con,
                   CASE WHEN coalesce((est.j->>'consensus')::bigint, 0) > 0 AND (est.j->>'attestations') IS NOT NULL
                        THEN round(((est.j->>'attestations')::bigint)::numeric / ((est.j->>'consensus')::bigint), 2)
                        ELSE NULL END,
                   NULL::numeric,
                   NULL::bigint
            FROM (SELECT public.laplace_estate_summary(false) AS j) est
            """;

        public const string WitnessInventory =
            """
            SELECT encode(public.blake3_send(witness), 'hex'),
                   trust,
                   CASE WHEN lineage IS NULL THEN NULL ELSE encode(public.blake3_send(lineage), 'hex') END,
                   CASE WHEN record_id IS NULL THEN NULL ELSE encode(public.blake3_send(record_id), 'hex') END,
                   CASE WHEN parent_witness IS NULL THEN NULL ELSE encode(public.blake3_send(parent_witness), 'hex') END,
                   coalesce(nullif(name, ''), encode(public.blake3_send(witness), 'hex')),
                   content_parts,
                   readings,
                   testimony_approx
            FROM public.laplace_witness_inventory($1::text)
            ORDER BY testimony_approx DESC, name, 1
            """;

        public const string SourceCountsApprox =
            """
            SELECT coalesce(nullif(name, ''), encode(public.blake3_send(witness), 'hex')),
                   readings,
                   parts,
                   encode(public.blake3_send(witness), 'hex'),
                   encode(public.blake3_send(record_id), 'hex'), trust
            FROM public.laplace_witnesses_named()
            ORDER BY 1, 4
            """;

        public const string MultiMatchClaimCount =
            """
            SELECT multi_match_claims
            FROM public.laplace_consensus_stats()
            """;

        public const string EntitiesAndConsensusExist = "SELECT has_entities, has_standings FROM public.laplace_nonempty()";

        public const string ReadinessInventory =
            """
            SELECT coalesce((e.j->>'entities')::bigint, 0),
                   coalesce((e.j->>'consensus')::bigint, 0),
                   ne.has_entities,
                   ne.has_standings,
                   coalesce(ra.missing_api, ARRAY[]::text[]),
                   coalesce(bi.missing_idx, ARRAY[]::text[])
            FROM (SELECT has_entities, has_standings FROM public.laplace_nonempty()) ne,
                 (SELECT public.laplace_estate_summary(false) AS j) e,
                 (
                     SELECT array_agg(fn) FILTER (
                         WHERE NOT EXISTS (
                             SELECT 1 FROM pg_catalog.pg_proc p
                             JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                             WHERE n.nspname = 'public' AND p.proname = fn
                         )
                     ) AS missing_api
                     FROM unnest(ARRAY['laplace_couple', 'laplace_salience', 'laplace_pull', 'laplace_standings', 'laplace_labels']) AS fn
                 ) ra,
                 (
                     SELECT array_agg(n.nspname || '.' || ic.relname) FILTER (WHERE NOT i.indisvalid OR NOT i.indisready) AS missing_idx
                     FROM pg_catalog.pg_index i
                     JOIN pg_catalog.pg_class ic ON ic.oid = i.indexrelid
                     JOIN pg_catalog.pg_class tc ON tc.oid = i.indrelid
                     JOIN pg_catalog.pg_namespace n ON n.oid = tc.relnamespace
                     WHERE n.nspname = 'public' AND tc.relname IN ('entity', 'physicality', 'attestation', 'consensus')
                 ) bi
            """;

        public const string PerfCacheProbe = "SELECT public.blake3_send(public.laplace_text_id('the'))";

        public const string ApiCatalog =
            """
            SELECT CASE WHEN n.nspname = 'public' THEN p.proname ELSE n.nspname || '.' || p.proname END AS name,
                   pg_catalog.pg_get_function_arguments(p.oid) AS args,
                   pg_catalog.pg_get_function_result(p.oid) AS returns,
                   CASE p.prokind WHEN 'p' THEN 'procedure' ELSE 'function' END AS kind
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            WHERE (n.nspname = 'ops' OR
                   (n.nspname = 'public' AND (left(p.proname,8) = 'laplace_' OR p.proname LIKE 'blake3%')
                    AND p.prokind = 'f' AND p.provolatile IN ('s','i') AND NOT p.prosecdef
                    AND EXISTS (SELECT FROM pg_catalog.pg_depend d
                        JOIN pg_catalog.pg_extension e ON e.oid = d.refobjid
                        WHERE d.classid = 'pg_catalog.pg_proc'::regclass AND d.objid = p.oid
                          AND d.refclassid = 'pg_catalog.pg_extension'::regclass AND d.deptype = 'e'
                          AND e.extname = 'laplace' AND e.extnamespace = n.oid)
                    AND NOT EXISTS (SELECT FROM unnest(p.proargtypes) a(id) JOIN pg_catalog.pg_type t ON t.oid = a.id
                        WHERE t.typname NOT IN ('bool','text','int2','int4','int8','float8','bytea','blake3','geometry',
                            '_bool','_text','_int2','_int4','_int8','_float8','_bytea','_blake3','_geometry'))))
              AND pg_catalog.has_schema_privilege(n.oid,'USAGE') AND pg_catalog.has_function_privilege(p.oid,'EXECUTE')
              AND ($1 = '' OR position(lower($1) IN lower(n.nspname || '.' || p.proname)) > 0)
            ORDER BY name, args
            """;

        public const string SourceStatus =
            """
            SELECT source, decode(source_id, 'hex'), known, ingested, evidence_approx,
                   has_entities, last_run_status, last_run_at, throughput_status, throughput_compared,
                   throughput_rows_per_s, throughput_baseline_rows_per_s, throughput_slowdown_ratio
            FROM ops.source_status($1::text)
            """;

        public const string SubstrateHealth =
            """
            SELECT 'fingerprint', public.laplace_fingerprint()
            UNION ALL
            SELECT v.metric, v.val
            FROM public.laplace_nonempty() n
            CROSS JOIN LATERAL (VALUES
                ('has_entities', n.has_entities::text),
                ('has_standings', n.has_standings::text)
            ) AS v(metric, val)
            """;

        public const string HighwayPopulation =
            """
            SELECT registry_ready, has_matching_mask
            FROM public.laplace_highway_ready()
            """;
    }

    public static class Lexical
    {
        public const string TaxonomyTree =
            """
            SELECT t.direction,
                   t.depth,
                   encode(t.child, 'hex'),
                   coalesce(t.child_label, encode(t.child, 'hex')),
                   t.confidence::numeric
            FROM public.laplace_taxonomy_tree($1::bytea, $2::text[], $3::text[], $4::int4, $5::int4, $6::int4) t
            """;

        public const string ResolveRef = "SELECT public.laplace_resolve_ref($1)";

        public const string ConceptMembers =
            """
            SELECT encode(subject_id, 'hex'),
                   coalesce(relation_label, 'member'),
                   coalesce(subject_label, encode(subject_id, 'hex')),
                   confidence::numeric,
                   witnesses
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 2::smallint, $2, false, false, 160)
            """;

        public const string ConceptPeers =
            """
            SELECT coalesce(public.laplace_label_text(public.blake3_send(c.entity), false), encode(public.blake3_send(c.entity), 'hex')),
                   coalesce(public.laplace_label_text(public.blake3_send(c.rel), false), 'peer'),
                   public.laplace_confidence(c.rating, c.deviation, 2::double precision),
                   encode(public.blake3_send(c.entity), 'hex'),
                   encode(public.blake3_send(c.rel), 'hex'), c.route
            FROM public.laplace_couple(ARRAY[public.blake3_from_bytea($1)], -1::bigint,
                '{}'::public.blake3[], 0::smallint, 0.0, 0,
                NULL::public.blake3[], 2::double precision, NULL::public.blake3,
                NULL::smallint, NULL::smallint, NULL::smallint[], NULL::smallint[]) c
            ORDER BY 3 DESC NULLS LAST, c.entity, c.route, c.rel
            LIMIT CASE WHEN $2 < 0 THEN NULL ELSE $2 END
            """;

        public const string WordPeerIdsBatch =
            """
            SELECT ($1::bytea[])[c.occ],
                   public.blake3_send(c.entity),
                   c.confidence
            FROM public.laplace_strand_peers(
                ARRAY(SELECT public.blake3_from_bytea(u) FROM unnest($1::bytea[]) AS u),
                $2::integer::bigint, '{}'::public.blake3[],
                NULL::public.blake3[], 2::double precision, NULL::public.blake3,
                NULL::smallint, NULL::smallint, NULL::smallint[], NULL::smallint[]) c
            ORDER BY c.occ, c.confidence DESC, c.claim
            """;

        public const string Senses =
            """
            SELECT encode(s.sense, 'hex'),
                   encode(s.synset, 'hex'),
                   s.synset_label,
                   s.confidence::numeric,
                   s.witnesses
            FROM public.laplace_lexical_senses($1::bytea, $2::text[], $3::int4) s
            """;

        public const string Translations =
            """
            SELECT t.translation,
                   t.language,
                   t.confidence::numeric,
                   t.witnesses
            FROM public.laplace_lexical_translations($1::text, $2::int4) t
            """;
    }

    public static class ResponseField
    {
        public const string LexiconRelations =
            """
            SELECT public.blake3_send(l.entity),
                   l.content,
                   false,
                   l.content IS NOT NULL AND lower(l.content) = ANY(coalesce($2::text[], ARRAY[]::text[])),
                   true
            FROM public.laplace_labels(ARRAY(SELECT public.blake3_from_bytea(r) FROM unnest($1::bytea[]) AS r WHERE r IS NOT NULL)) l
            """;

        public const string LexiconDescriptions =
            """
            SELECT DISTINCT ON (c.subject_id)
                   c.subject_id,
                   c.object_label,
                   false
            FROM public.laplace_entity_claims($1::bytea[], 1::smallint, -1, false, false, 0) c
            WHERE c.object_label IS NOT NULL
              AND lower(c.relation_label) = ANY(ARRAY[
                  'label', 'rdfs:label', 'name',
                  'definition', 'definitions', 'definition of the synset',
                  'synset gloss', 'skos:definition', 'short definition', 'gloss'
              ])
            ORDER BY c.subject_id,
                     (lower(c.relation_label) = ANY(ARRAY['label', 'rdfs:label', 'name'])) DESC,
                     (left(c.object_label, 1) = '[') ASC,
                     c.confidence DESC,
                     c.matches DESC,
                     c.claim_id
            """;

        public const string LexiconReadings =
            """
            SELECT r.ordinal,
                   r.hop,
                   r.subject,
                   coalesce(r.subject_label, encode(r.subject, 'hex')),
                   r.relation,
                   coalesce(r.relation_label, encode(r.relation, 'hex')),
                   r.target,
                   coalesce(r.target_label, encode(r.target, 'hex')),
                   r.claim,
                   r.via_claim,
                   r.rating,
                   r.deviation,
                   r.matches,
                   r.witnesses,
                   r.subject_upos
            FROM public.laplace_lexical_readings($1::bytea[], $2::text[], $3::int, 0, $4::text) r
            """;

        public const string ExportSnapshot = "SELECT pg_catalog.pg_export_snapshot()";
    }

    public static class Search
    {
        public const string ComputeSalience =
            """
            SELECT public.blake3_send(s.id),
                   coalesce(s.info_bits, 0.0::double precision),
                   coalesce(s.salience, 0.0::double precision)
            FROM public.laplace_salience(
                ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($1::bytea[]) AS x)
            ) s
            WHERE s.id IS NOT NULL
            """;

        public const string SearchCodeFiles =
            """
            SELECT encode(s.file, 'hex'),
                   s.file_path,
                   encode(s.unit, 'hex'),
                   s.unit_tier,
                   s.matched_keys,
                   s.snippet
            FROM public.laplace_search_code($1::bytea[], $2::text, $3::int4, $4::int4) s
            """;
    }

    public static class EditionStore
    {
        public const string Perceptions =
            """
            SELECT laplace_text(cut_name),laplace_text(scene_name),beat,occurrence::text,
                   person::text,laplace_text(reader),age,medium,reception,laplace_text(words),
                   laplace_text(speech_act),relation::text,life_stage::text
            FROM laplace_perceptions(@root::blake3,@witness::blake3)
            """;

        public const string Readings =
            """
            SELECT laplace_text(cut_name),laplace_text(scene_name),beat,account::text,
                   person::text,laplace_text(reader),slot,laplace_text(mark),laplace_text(term),
                   example::text,lesson::text,disputed,resolved::text
            FROM laplace_aligned_readings(@root::blake3,@witness::blake3)
            """;

        public const string Read =
            """
            SELECT claim::text, context::text, occurrences, score
            FROM laplace_testimony(@ids::blake3[],ARRAY[@w::blake3]) WHERE source=@w::blake3
            """;

        public const string Languages =
            """
            SELECT i,laplace_text((laplace_parts(path))[1]) FROM laplace_claims_each(
                @nameIds::blake3[],NULL,'{}','{}',2::smallint,
                ARRAY[@nameRel::blake3],3,NULL,
                ARRAY(SELECT witness FROM laplace_witnesses_named() WHERE record_id=@isoId::blake3))
            """;
    }

    public static class StoryResearch
    {
        public const string ReadPassage =
            """
            SELECT r.sentence, r.passage, r.disposition, w.witness::text,
                   r.subject, r.predicate, r.object_text, r.relation::text, r.context::text,
                   r.evidence::text[], r.declared_names
            FROM laplace_witnesses_named() w
            CROSS JOIN LATERAL laplace_named_predications(@passage,w.witness,@names) r
            WHERE w.name='Universal Dependencies treebanks' AND w.trust>0
            ORDER BY r.sentence, w.witness
            """;

        public const string Actions =
            """
            SELECT subject_label,relation_label,object_label,encode(claim_id,'hex'),NULL::text,witnesses,sources_csv
            FROM laplace_entity_claims(ARRAY[@termId],1::smallint,96,true,true,512,@relations,ARRAY[@absent])
            """;

        public const string Lexical =
            """
            SELECT subject_label,relation_label,target_label,encode(claim,'hex'),encode(via_claim,'hex'),witnesses,NULL::text
            FROM laplace_lexical_resolve(@termId,ARRAY['definition','example','hypernym'],24,420)
            """;

        public const string Translations = "SELECT translation, language, witnesses FROM laplace_lexical_translations(@term,256)";
    }

    public static class WriterCatalog
    {
        public const string Senses =
            """
            SELECT encode(s.sense,'hex'),s.synset_label
            FROM laplace_lexical_senses(@termId,ARRAY['definition'],24) s
            """;
    }

    public static class IngestJournalFiles
    {
        public const string Merge =
            """
            INSERT INTO app.ingest_run_files AS stored (
                run_id, file_label, source_name, file_id, status, started_at, ended_at,
                bytes, records, entities, physicalities, attestations, error
            )
            SELECT $1, f.* FROM unnest($2::text[], $3::text[], $4::text[], $5::text[],
                $6::timestamptz[], $7::timestamptz[], $8::bigint[], $9::bigint[],
                $10::bigint[], $11::bigint[], $12::bigint[], $13::text[]) AS f
            ON CONFLICT (run_id, file_label) DO UPDATE SET
                source_name = EXCLUDED.source_name,
                file_id = COALESCE(EXCLUDED.file_id, stored.file_id),
                status = CASE WHEN stored.ended_at IS NOT NULL AND EXCLUDED.ended_at IS NULL
                              THEN stored.status ELSE EXCLUDED.status END,
                started_at = LEAST(stored.started_at, EXCLUDED.started_at),
                ended_at = COALESCE(EXCLUDED.ended_at, stored.ended_at),
                bytes = GREATEST(stored.bytes, EXCLUDED.bytes),
                records = GREATEST(stored.records, EXCLUDED.records),
                entities = GREATEST(stored.entities, EXCLUDED.entities),
                physicalities = GREATEST(stored.physicalities, EXCLUDED.physicalities),
                attestations = GREATEST(stored.attestations, EXCLUDED.attestations),
                error = COALESCE(EXCLUDED.error, stored.error)
            """;
    }

    public static class IngestJournal
    {
        public const string CurrentGeneration =
            """
            SELECT d.oid::text || '/' || e.oid::text || '/' || a.oid::text,
                   CASE WHEN $1 THEN ARRAY(SELECT w.witness::text FROM public.laplace_witness_trust() w) ELSE ARRAY[]::text[] END
            FROM pg_catalog.pg_database d, pg_catalog.pg_extension e
            JOIN pg_catalog.pg_class a ON a.relnamespace=e.extnamespace AND a.relname='attestation'
            WHERE d.datname=current_database() AND e.extname='laplace'
            """;

        public const string RegisteredRecipes =
            """
            SELECT source_id, min(source_name)
            FROM app.ingest_runs
            WHERE source_id = ANY($1) AND status = 'completed'
            GROUP BY source_id HAVING count(DISTINCT source_name) = 1
            """;

        public const string LatestRunsBySource =
            """
            SELECT DISTINCT ON (source_name)
                   source_name, run_id::text, status, phase, started_at, ended_at
            FROM app.ingest_runs
            WHERE substrate_generation = $1 AND run_kind = 'recipe'
            ORDER BY source_name, started_at DESC NULLS LAST, run_id DESC
            """;

        public const string ListRuns =
            """
            SELECT run_id::text, parent_run_id::text, run_kind, target_label, trace_id,
                   source_name, source_id, host, pid, status, phase,
                   started_at, ended_at, files_done, files_total,
                   bytes_done, bytes_total, entities, physicalities,
                   attestations, attestations_measured,
                   records_done, claims_staged, compositions_total, compositions_reused,
                   presence_rounds, presence_calls, presence_ids, cached_roots,
                   decompose_ms, verify_ms, dedup_ms, copy_ms, publish_ms, gin_ms,
                   elapsed_ms, error, substrate_generation
            FROM app.ingest_runs
            WHERE ($2::text IS NULL OR substrate_generation = $2 OR
                   (substrate_generation IS NULL AND status <> 'running'
                    AND source_id = ANY($4) AND source_name = ANY($5)))
              AND ($3::text IS NULL OR source_id = $3)
              AND ($6::text IS NULL OR $6 = 'all'
                   OR ($6 = 'recipe' AND run_kind IN ('recipe', 'campaign'))
                   OR ($6 = 'direct' AND run_kind IN ('direct', 'witness'))
                   OR run_kind = $6)
              AND ($7::uuid IS NULL OR parent_run_id = $7)
              AND ($8::text[] IS NULL OR run_kind = 'campaign' OR source_name = ANY($8))
            ORDER BY (status = 'running') DESC, started_at DESC NULLS LAST, run_id
            LIMIT $1;
            """;

        public const string ListFiles =
            """
            SELECT run_id::text, file_label, source_name, file_id, status,
                   started_at, ended_at, bytes, records, entities, physicalities, attestations, error
            FROM app.ingest_run_files
            WHERE run_id = $1
              AND (NOT $6::boolean OR status = 'failed' OR nullif(error, '') IS NOT NULL)
              AND ($3::text IS NULL OR EXISTS (SELECT FROM app.ingest_runs r
                   WHERE r.run_id = $1 AND (r.substrate_generation = $3 OR
                     (r.substrate_generation IS NULL AND r.status <> 'running'
                      AND r.source_id = ANY($4) AND r.source_name = ANY($5)))))
            ORDER BY (status IN ('running', 'failed')) DESC, started_at DESC NULLS LAST, file_label COLLATE "C"
            LIMIT $2;
            """;

        public static string ListEvents(bool after, bool before, bool reverse) =>
            $"""
            SELECT e.event_id, e.run_id::text, e.occurred_at, e.level, e.phase,
                   e.event_kind, e.source_name, e.file_label, e.message, e.details::text
            FROM app.ingest_run_events e
            WHERE e.run_id = $1
              AND ($3::text IS NULL OR e.level = $3)
              AND ($4::text IS NULL OR EXISTS (SELECT FROM app.ingest_runs r
                   WHERE r.run_id = $1 AND r.substrate_generation = $4))
            {(after ? "AND e.event_id > $5" : before ? "AND e.event_id < $5" : "")}
            ORDER BY e.event_id {(reverse ? "DESC" : "ASC")}
            LIMIT $2;
            """;

        public const string CloseRun =
            """
            UPDATE app.ingest_runs
            SET status = $2,
                phase = $2,
                ended_at = COALESCE(ended_at, now()),
                updated_at = now()
            WHERE run_id = $1 AND substrate_generation = $3 AND status = 'running';
            """;

        public const string ClearHistory =
            """
            DELETE FROM app.ingest_runs
            WHERE (substrate_generation = $1 AND status <> 'running' AND run_kind <> 'campaign' AND NOT (source_name = ANY($2)))
               OR (substrate_generation IS DISTINCT FROM $1 AND status = 'running')
            """;

        public const string ClearGeneration =
            """
            DELETE FROM app.ingest_runs WHERE substrate_generation = $1 AND status <> 'running'
            """;
    }

    public static class IngestQueue
    {
        public const string Listen = "LISTEN laplace_ingest_queue";

        public const string Start =
            """
            UPDATE app.ingest_queue
            SET status = 'failed',
                ended_at = COALESCE(ended_at, now()),
                error = COALESCE(NULLIF(error, ''), 'Server restarted before queued job completed')
            WHERE status = 'running';
            """;

        public const string SetPaused =
            """
            INSERT INTO app.ingest_queue_control (singleton, paused, updated_at)
            VALUES (true, $1, now())
            ON CONFLICT (singleton) DO UPDATE SET paused = EXCLUDED.paused, updated_at = now();
            """;

        public const string ClearPending =
            """
            UPDATE app.ingest_queue
            SET status = 'cancelled', ended_at = now(), error = 'Cleared from queue'
            WHERE status = 'queued';
            """;

        public const string ClearFinished =
            """
            DELETE FROM app.ingest_queue
            WHERE status IN ('completed', 'failed', 'cancelled');
            """;

        public const string InsertAtPosition =
            """
            INSERT INTO app.ingest_queue
                (queue_id, position, item_kind, source_name, target_path, arguments, chain_ingest, status, host, trace_id, created_at)
            VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, 'queued', $8, $9, $10)
            RETURNING position;
            """;

        public const string Append =
            """
            INSERT INTO app.ingest_queue
                (queue_id, item_kind, source_name, target_path, arguments, chain_ingest, status, host, trace_id, created_at)
            VALUES ($1, $2, $3, $4, $5::jsonb, $6, 'queued', $7, $8, $9)
            RETURNING position;
            """;

        public const string MarkItemRunningLocked =
            """
            UPDATE app.ingest_queue
            SET status = 'running',
                pid = $2,
                process_run_id = $3,
                trace_id = COALESCE(trace_id, $4),
                started_at = $5,
                ended_at = NULL,
                error = NULL
            WHERE queue_id = $1
            RETURNING queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                      status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at;
            """;

        public const string UpdateItemStatusLocked =
            """
            UPDATE app.ingest_queue
            SET status = $2,
                exit_code = COALESCE($3, exit_code),
                error = COALESCE($4, error),
                ended_at = COALESCE(ended_at, $5)
            WHERE queue_id = $1
            RETURNING queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                      status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at;
            """;

        public const string UpdatePositionsLocked = "UPDATE app.ingest_queue SET position = $2 WHERE queue_id = $1 AND status = 'queued';";

        public const string ReadPaused = "SELECT paused FROM app.ingest_queue_control WHERE singleton = true;";

        public const string ReadSnapshot =
            """
            (SELECT queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                    status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at
             FROM app.ingest_queue
             WHERE status IN ('running', 'queued')
             ORDER BY (status = 'running') DESC, position ASC, created_at ASC)
            UNION ALL
            (SELECT queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                    status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at
             FROM app.ingest_queue
             WHERE status IN ('completed', 'failed', 'cancelled')
             ORDER BY ended_at DESC NULLS LAST, created_at DESC
             LIMIT 25);
            """;
    }

    public static class KnowledgePackage
    {
        public const string ListForTenant =
            """
            SELECT p.package_id, p.display_name, p.visibility, p.witness_ids, p.min_trust, p.updated_at,
                   (p.visibility = 'public' OR g.package_id IS NOT NULL) AS granted
            FROM app.knowledge_packages p
            LEFT JOIN app.tenant_knowledge_packages g
              ON g.package_id = p.package_id AND g.tenant_id = $1
            WHERE $2 OR p.visibility = 'public' OR g.package_id IS NOT NULL
            ORDER BY p.package_id
            """;

        public const string TryGet =
            """
            SELECT package_id, display_name, visibility, witness_ids, min_trust, updated_at
            FROM app.knowledge_packages
            WHERE package_id = $1
            LIMIT 1
            """;

        public const string UpsertPackage =
            """
            INSERT INTO app.knowledge_packages (package_id, display_name, visibility, witness_ids, min_trust, updated_at)
            VALUES ($1, $2, $3, $4, $5, now())
            ON CONFLICT (package_id) DO UPDATE SET
                display_name = EXCLUDED.display_name,
                visibility = EXCLUDED.visibility,
                witness_ids = EXCLUDED.witness_ids,
                min_trust = EXCLUDED.min_trust,
                updated_at = now()
            RETURNING package_id, display_name, visibility, witness_ids, min_trust, updated_at
            """;

        public const string GrantPackage =
            """
            INSERT INTO app.tenant_knowledge_packages (tenant_id, package_id, granted_by, granted_at)
            VALUES ($1, $2, $3, now())
            ON CONFLICT (tenant_id, package_id) DO UPDATE SET
                granted_by = EXCLUDED.granted_by,
                granted_at = now()
            RETURNING tenant_id, package_id, granted_by, granted_at
            """;

        public const string RevokeGrant = "DELETE FROM app.tenant_knowledge_packages WHERE tenant_id = $1 AND package_id = $2";

        public const string FetchPackages =
            """
            SELECT package_id, display_name, visibility, witness_ids, min_trust, updated_at
            FROM app.knowledge_packages
            WHERE package_id = ANY($1)
            """;

        public const string FetchTenantGrants =
            """
            SELECT package_id
            FROM app.tenant_knowledge_packages
            WHERE tenant_id = $1 AND package_id = ANY($2)
            """;

        public const string List =
            """
            SELECT witness_id, owner_tenant, license_kind, display_name, updated_at
            FROM app.witness_payees
            WHERE ($1::text IS NULL OR witness_id = $1)
              AND ($2::text IS NULL OR owner_tenant = $2 OR license_kind = 'open_license')
            ORDER BY witness_id
            """;

        public const string GetByWitnessIds =
            """
            SELECT witness_id, owner_tenant, license_kind, display_name, updated_at
            FROM app.witness_payees
            WHERE witness_id = ANY($1)
            """;

        public const string Upsert =
            """
            INSERT INTO app.witness_payees (witness_id, owner_tenant, license_kind, display_name, updated_at)
            VALUES ($1, $2, $3, $4, now())
            ON CONFLICT (witness_id) DO UPDATE SET
                owner_tenant = EXCLUDED.owner_tenant,
                license_kind = EXCLUDED.license_kind,
                display_name = EXCLUDED.display_name,
                updated_at = now()
            RETURNING witness_id, owner_tenant, license_kind, display_name, updated_at
            """;
    }

    public static class PatreonEntitlement
    {
        public const string FindLinkByTenant =
            """
            SELECT tenant_id, patreon_user_id, patreon_member_id, email, tier, pledge_cents,
                   status, mapped_plan_id, granted_packages, linked_at, updated_at
            FROM app.patreon_links
            WHERE tenant_id = $1
            LIMIT 1
            """;

        public const string FindLinkByPatreonUser =
            """
            SELECT tenant_id, patreon_user_id, patreon_member_id, email, tier, pledge_cents,
                   status, mapped_plan_id, granted_packages, linked_at, updated_at
            FROM app.patreon_links
            WHERE patreon_user_id = $1
            LIMIT 1
            """;

        public const string FindLinkByEmail =
            """
            SELECT tenant_id, patreon_user_id, patreon_member_id, email, tier, pledge_cents,
                   status, mapped_plan_id, granted_packages, linked_at, updated_at
            FROM app.patreon_links
            WHERE lower(email) = lower($1)
            LIMIT 1
            """;

        public const string UpsertLink =
            """
            INSERT INTO app.patreon_links
                (tenant_id, patreon_user_id, patreon_member_id, email, tier, pledge_cents,
                 status, mapped_plan_id, granted_packages, linked_at, updated_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, now())
            ON CONFLICT (tenant_id) DO UPDATE SET
                patreon_user_id = EXCLUDED.patreon_user_id,
                patreon_member_id = EXCLUDED.patreon_member_id,
                email = EXCLUDED.email,
                tier = EXCLUDED.tier,
                pledge_cents = EXCLUDED.pledge_cents,
                status = EXCLUDED.status,
                mapped_plan_id = EXCLUDED.mapped_plan_id,
                granted_packages = EXCLUDED.granted_packages,
                updated_at = now()
            """;
    }
}
