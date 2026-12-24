-- Adds likes and replies to Laggy's notifications. Run it once in Supabase: SQL Editor > New query > paste > Run.
-- It keeps every post, comment and like. Running it again is harmless.
-- (supabase-setup.sql already contains all of this, for a new project.)

begin;

-- When a comment was liked. Likes from before this stay without a time and use the comment's.
alter table public.votes add column if not exists created_at timestamptz;
alter table public.votes alter column created_at set default now();

drop function if exists public.activity(int);
-- What other people did with the caller's posts and comments, newest first (the bell in Laggy):
-- comments on their posts, replies ("@Name ..." or later comments on a post they commented on) and likes.
create function public.activity(p_limit int default 40) returns json
language sql stable security definer set search_path = public, pg_temp as $$
    with me as (select id, lower('@' || name) as tag from public.profiles where id = auth.uid()),
    found as (
        select case when lower(left(r.body, char_length(me.tag))) = me.tag then 'reply'
                    when t.author_id = me.id then 'comment' else 'thread' end as kind,
               r.id as comment_id, t.id as post_id, t.title, t.body as post_body, r.body as text, r.author_id as actor, r.created_at
        from me
        join public.replies r on r.author_id <> me.id and not r.hidden
        join public.threads t on t.id = r.thread_id
        where t.author_id = me.id
           or (not t.hidden and exists (select 1 from public.replies mine
                                        where mine.thread_id = t.id and mine.author_id = me.id and mine.created_at < r.created_at))
        union all
        select 'post_like', null, t.id, t.title, t.body, '', l.user_id, l.created_at
        from me
        join public.threads t on t.author_id = me.id
        join public.post_likes l on l.thread_id = t.id and l.user_id <> me.id
        union all
        select 'comment_like', r.id, t.id, t.title, t.body, r.body, v.user_id, coalesce(v.created_at, r.created_at)
        from me
        join public.replies r on r.author_id = me.id
        join public.threads t on t.id = r.thread_id and (not t.hidden or t.author_id = me.id)
        join public.votes v on v.reply_id = r.id and v.user_id <> me.id
    )
    select coalesce(json_agg(x order by x.created_at desc), '[]'::json) from (
        select f.kind, f.comment_id, f.post_id, left(coalesce(f.title, nullif(f.post_body, ''), 'your post'), 80) as post_text,
               left(f.text, 120) as text, p.name as author, p.avatar_url as author_avatar, f.created_at
        from found f join public.profiles p on p.id = f.actor
        order by f.created_at desc
        limit least(greatest(coalesce(p_limit, 40), 1), 100)
    ) x
$$;

revoke execute on function public.activity(int) from public, anon;
grant execute on function public.activity(int) to authenticated;

commit;

-- Tell the API about the new function right away.
notify pgrst, 'reload schema';
