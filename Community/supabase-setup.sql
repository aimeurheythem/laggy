-- Laggy Community: database and media storage for Supabase (version 2: social feed).
-- Run in the Supabase dashboard: SQL Editor > New query > paste this whole file > Run.
--
-- It can run again on the same project. Each run DELETES every post, comment, like and report
-- (it rebuilds those tables), but keeps accounts and who is a moderator (public.profiles).
-- Uploaded pictures and videos stay in storage; posts that pointed to them are gone.
--
-- Security model:
--   * Every table has row-level security on and NO policies, and anon/authenticated lose all table rights.
--     Nothing can read or write a table directly through the public API.
--   * Every action goes through one of the functions below. They run as the owner (security definer),
--     check who is calling (auth.uid()), whether they are banned or a moderator, rate limits and lengths.
--   * Only the functions named in the GRANT block at the end can be called, and only by the roles listed there.
--   * Media lives in the public storage bucket "media". People upload only into their own folder (<user id>/...),
--     only JPEG pictures and MP4 videos, 50 MB at most per file, 30 files per hour, and not while banned.

-- ------------------------------------------------------------------ clean slate (keeps profiles)

drop trigger if exists laggy_sync_profile on auth.users;
do $$ begin
    if to_regclass('public.threads') is not null then
        drop function if exists public._post_json(public.threads);
        drop function if exists public._thread_visible(public.threads);
    end if;
end $$;
drop table if exists public.post_likes, public.reports, public.votes, public.replies, public.threads cascade;

drop function if exists public.list_threads(text, text, timestamptz, int);
drop function if exists public.get_thread(bigint);
drop function if exists public.create_thread(text, text, text, text);
drop function if exists public.create_reply(bigint, text);
drop function if exists public.edit_thread(bigint, text, text, text);
drop function if exists public.edit_reply(bigint, text);
drop function if exists public.delete_thread(bigint);
drop function if exists public.delete_reply(bigint);
drop function if exists public.vote(bigint, boolean);
drop function if exists public.mark_solved(bigint, bigint);
drop function if exists public.my_new_replies(timestamptz);
drop function if exists public.feed(text, text, timestamptz, bigint, int);
drop function if exists public.get_post(bigint);
drop function if exists public.comments(bigint);
drop function if exists public.create_post(text, text, text, text, jsonb, text);
drop function if exists public.create_comment(bigint, text);
drop function if exists public.edit_post(bigint, text, text, text);
drop function if exists public.edit_comment(bigint, text);
drop function if exists public.delete_post(bigint);
drop function if exists public.delete_comment(bigint);
drop function if exists public.like_post(bigint, boolean);
drop function if exists public.like_comment(bigint, boolean);
drop function if exists public.mark_solution(bigint, bigint);
drop function if exists public.report(text, bigint, text);
drop function if exists public.notifications(timestamptz);
drop function if exists public.activity(int);
drop function if exists public.me();
drop function if exists public.admin_queue();
drop function if exists public.admin_set_hidden(text, bigint, boolean);
drop function if exists public.admin_ban(uuid, boolean);
drop function if exists public._can_upload();
drop function if exists public._poster();
drop function if exists public._is_admin();
drop function if exists public._like_escape(text);
drop function if exists public._sync_profile();

-- ------------------------------------------------------------------ tables

create table if not exists public.profiles (
    id         uuid primary key references auth.users (id) on delete cascade,
    name       text not null default 'Gamer' check (char_length(name) between 1 and 32),
    is_admin   boolean not null default false,
    banned     boolean not null default false,
    created_at timestamptz not null default now()
);
alter table public.profiles add column if not exists avatar_url text check (avatar_url is null or char_length(avatar_url) <= 300);

-- A post. "question" posts carry a title and can have one comment marked as the solution.
-- media: up to 4 pictures, or 1 video: [{"type":"image"|"video","path":"<user id>/<uuid>.jpg","w":1600,"h":900,"poster":null}]
--        (a video's poster is a JPEG frame from it, also in the user's folder)
create table public.threads (
    id              bigint generated always as identity primary key,
    author_id       uuid not null references public.profiles (id) on delete cascade,
    kind            text not null default 'post' check (kind in ('post', 'question')),
    category        text not null check (category in ('network', 'fps', 'settings', 'games', 'general')),
    title           text check (title is null or char_length(title) between 5 and 120),
    body            text not null default '' check (char_length(body) <= 5000),
    media           jsonb not null default '[]'::jsonb check (jsonb_typeof(media) = 'array' and jsonb_array_length(media) <= 4),
    setup           text check (setup is null or char_length(setup) <= 1500),
    hidden          boolean not null default false,
    solved_reply_id bigint,
    reply_count     int not null default 0,
    like_count      int not null default 0,
    created_at      timestamptz not null default now(),
    edited_at       timestamptz,
    last_activity   timestamptz not null default now(),
    check (kind = 'post' or title is not null),
    check (char_length(btrim(body)) > 0 or jsonb_array_length(media) > 0 or title is not null)
);

-- A comment on a post.
create table public.replies (
    id         bigint generated always as identity primary key,
    thread_id  bigint not null references public.threads (id) on delete cascade,
    author_id  uuid not null references public.profiles (id) on delete cascade,
    body       text not null check (char_length(body) between 1 and 2000),
    hidden     boolean not null default false,
    score      int not null default 0,
    created_at timestamptz not null default now(),
    edited_at  timestamptz
);

alter table public.threads
    add constraint threads_solved_reply_fk foreign key (solved_reply_id) references public.replies (id) on delete set null;

create table public.post_likes (
    thread_id  bigint not null references public.threads (id) on delete cascade,
    user_id    uuid not null references public.profiles (id) on delete cascade,
    created_at timestamptz not null default now(),
    primary key (thread_id, user_id)
);

-- Likes on comments.
create table public.votes (
    reply_id   bigint not null references public.replies (id) on delete cascade,
    user_id    uuid not null references public.profiles (id) on delete cascade,
    created_at timestamptz default now(),
    primary key (reply_id, user_id)
);

create table public.reports (
    id          bigint generated always as identity primary key,
    kind        text not null check (kind in ('thread', 'reply')),
    target_id   bigint not null,
    reporter_id uuid not null references public.profiles (id) on delete cascade,
    reason      text not null default '' check (char_length(reason) <= 300),
    resolved    boolean not null default false,
    created_at  timestamptz not null default now(),
    unique (kind, target_id, reporter_id)
);

create index threads_feed_idx on public.threads (created_at desc, id desc);
create index threads_category_idx on public.threads (category, created_at desc, id desc);
create index threads_author_idx on public.threads (author_id, created_at desc);
create index replies_thread_idx on public.replies (thread_id, created_at);
create index replies_author_idx on public.replies (author_id, created_at desc);
create index post_likes_user_idx on public.post_likes (user_id);
create index reports_target_idx on public.reports (kind, target_id) where not resolved;
create index reports_reporter_idx on public.reports (reporter_id, created_at desc);

alter table public.profiles enable row level security;
alter table public.threads enable row level security;
alter table public.replies enable row level security;
alter table public.post_likes enable row level security;
alter table public.votes enable row level security;
alter table public.reports enable row level security;

revoke all on public.profiles, public.threads, public.replies, public.post_likes, public.votes, public.reports
    from anon, authenticated, public;

-- ------------------------------------------------------------------ profiles from Discord sign-in

-- Name and picture come from Discord. Laggy never sees an email address.
-- Only Discord's own picture server is accepted as an avatar address.
create function public._sync_profile() returns trigger
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    n text := left(btrim(coalesce(
        new.raw_user_meta_data -> 'custom_claims' ->> 'global_name',
        new.raw_user_meta_data ->> 'full_name',
        new.raw_user_meta_data ->> 'name',
        '')), 32);
    a text := new.raw_user_meta_data ->> 'avatar_url';
begin
    if n = '' then n := 'Gamer'; end if;
    if a is null or a !~ '^https://cdn\.discordapp\.com/[A-Za-z0-9_./-]+$' or char_length(a) > 300 then a := null; end if;
    insert into public.profiles (id, name, avatar_url) values (new.id, n, a)
    on conflict (id) do update set name = excluded.name, avatar_url = excluded.avatar_url;
    return new;
end $$;

create trigger laggy_sync_profile
    after insert or update of raw_user_meta_data on auth.users
    for each row execute function public._sync_profile();

-- Fill in pictures for people who signed in before this version.
update public.profiles p set avatar_url = u.raw_user_meta_data ->> 'avatar_url'
from auth.users u
where u.id = p.id and char_length(u.raw_user_meta_data ->> 'avatar_url') <= 300
  and u.raw_user_meta_data ->> 'avatar_url' ~ '^https://cdn\.discordapp\.com/[A-Za-z0-9_./-]+$';

-- ------------------------------------------------------------------ helpers

create function public._is_admin() returns boolean
language sql stable security definer set search_path = public, pg_temp as $$
    select coalesce((select is_admin from public.profiles where id = auth.uid()), false)
$$;

-- The caller's id. Fails when signed out, without a profile, or banned.
create function public._poster() returns uuid
language plpgsql stable security definer set search_path = public, pg_temp as $$
declare
    p public.profiles;
begin
    if auth.uid() is null then
        raise exception 'Sign in with Discord first.';
    end if;
    select * into p from public.profiles where id = auth.uid();
    if not found then
        raise exception 'Your profile is missing. Sign out and sign in again.';
    end if;
    if p.banned then
        raise exception 'Your account is banned from posting in the Laggy community.';
    end if;
    return p.id;
end $$;

create function public._thread_visible(t public.threads) returns boolean
language sql stable security definer set search_path = public, pg_temp as $$
    select not t.hidden or t.author_id = auth.uid() or public._is_admin()
$$;

-- Escapes LIKE wildcards so a search for "100%" means the text "100%".
create function public._like_escape(s text) returns text
language sql immutable as $$
    select replace(replace(replace(s, '\', '\\'), '%', '\%'), '_', '\_')
$$;

-- Storage upload check (used by the storage policy below): signed in, not banned, at most 30 files an hour.
create function public._can_upload() returns boolean
language sql stable security definer set search_path = public, pg_temp as $$
    select auth.uid() is not null
       and exists (select 1 from public.profiles where id = auth.uid() and not banned)
       and (select count(*) from storage.objects o
            where o.bucket_id = 'media' and o.name like auth.uid()::text || '/%'
              and o.created_at > now() - interval '1 hour') < 30
$$;

-- One post as the app reads it.
create function public._post_json(t public.threads) returns json
language sql stable security definer set search_path = public, pg_temp as $$
    select json_build_object(
        'id', t.id, 'kind', t.kind, 'category', t.category, 'title', t.title, 'body', t.body,
        'media', t.media, 'setup', t.setup, 'hidden', t.hidden,
        'author', p.name, 'author_avatar', p.avatar_url, 'mine', coalesce(t.author_id = auth.uid(), false),
        'reply_count', t.reply_count, 'like_count', t.like_count,
        'liked', exists (select 1 from public.post_likes l where l.thread_id = t.id and l.user_id = auth.uid()),
        'solved_reply_id', t.solved_reply_id, 'created_at', t.created_at, 'edited_at', t.edited_at)
    from public.profiles p where p.id = t.author_id
$$;

-- ------------------------------------------------------------------ media storage

insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('media', 'media', true, 52428800, array['image/jpeg', 'video/mp4'])
on conflict (id) do update
    set public = true, file_size_limit = excluded.file_size_limit, allowed_mime_types = excluded.allowed_mime_types;

drop policy if exists laggy_media_insert on storage.objects;
drop policy if exists laggy_media_select on storage.objects;
drop policy if exists laggy_media_delete on storage.objects;

create policy laggy_media_insert on storage.objects for insert to authenticated
    with check (bucket_id = 'media' and (storage.foldername(name))[1] = auth.uid()::text and public._can_upload());

-- Own files only (needed to delete them). Everyone reads the bucket through its public address.
create policy laggy_media_select on storage.objects for select to authenticated
    using (bucket_id = 'media' and (storage.foldername(name))[1] = auth.uid()::text);

create policy laggy_media_delete on storage.objects for delete to authenticated
    using (bucket_id = 'media' and (storage.foldername(name))[1] = auth.uid()::text);

-- ------------------------------------------------------------------ reading (signed out too)

-- Newest first. Paging: pass the created_at and id of the last post already shown.
create function public.feed(p_category text default null, p_query text default null,
                            p_before_time timestamptz default null, p_before_id bigint default null,
                            p_limit int default 15) returns json
language sql stable security definer set search_path = public, pg_temp as $$
    select coalesce(json_agg(public._post_json(x) order by x.created_at desc, x.id desc), '[]'::json) from (
        select t.*
        from public.threads t
        where public._thread_visible(t)
          and (p_category is null or t.category = p_category)
          and (coalesce(btrim(p_query), '') = ''
               or coalesce(t.title, '') || ' ' || t.body ilike '%' || public._like_escape(left(btrim(p_query), 80)) || '%')
          and (p_before_time is null or (t.created_at, t.id) < (p_before_time, coalesce(p_before_id, 9223372036854775807)))
        order by t.created_at desc, t.id desc
        limit least(greatest(coalesce(p_limit, 15), 1), 30)
    ) x
$$;

create function public.get_post(p_id bigint) returns json
language plpgsql stable security definer set search_path = public, pg_temp as $$
declare
    t public.threads;
begin
    select * into t from public.threads where id = p_id;
    if not found or not public._thread_visible(t) then
        raise exception 'This post was deleted or hidden.';
    end if;
    return public._post_json(t);
end $$;

-- A post's comments, oldest first. Hidden ones only for their author and moderators.
create function public.comments(p_post bigint) returns json
language plpgsql stable security definer set search_path = public, pg_temp as $$
declare
    t public.threads;
    admin boolean := public._is_admin();
    result json;
begin
    select * into t from public.threads where id = p_post;
    if not found or not public._thread_visible(t) then
        raise exception 'This post was deleted or hidden.';
    end if;
    select coalesce(json_agg(json_build_object(
        'id', r.id, 'body', r.body, 'author', p.name, 'author_avatar', p.avatar_url,
        'mine', coalesce(r.author_id = auth.uid(), false), 'hidden', r.hidden, 'score', r.score,
        'liked', exists (select 1 from public.votes v where v.reply_id = r.id and v.user_id = auth.uid()),
        'created_at', r.created_at, 'edited_at', r.edited_at) order by r.created_at), '[]'::json)
    into result
    from public.replies r join public.profiles p on p.id = r.author_id
    where r.thread_id = p_post and (not r.hidden or r.author_id = auth.uid() or admin);
    return result;
end $$;

-- The signed-in user. Null when signed out.
create function public.me() returns json
language sql stable security definer set search_path = public, pg_temp as $$
    select json_build_object('id', id, 'name', name, 'avatar_url', avatar_url, 'is_admin', is_admin, 'banned', banned)
    from public.profiles where id = auth.uid()
$$;

-- ------------------------------------------------------------------ posting

create function public.create_post(p_category text, p_kind text, p_title text, p_body text,
                                   p_media jsonb default '[]'::jsonb, p_setup text default null) returns bigint
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
    m jsonb := coalesce(p_media, '[]'::jsonb);
    item jsonb;
    images int := 0;
    videos int := 0;
    clean jsonb := '[]'::jsonb;
    new_id bigint;
begin
    if (select count(*) from public.threads where author_id = uid and created_at > now() - interval '1 hour') >= 10 then
        raise exception 'You can post 10 times per hour. Try again later.';
    end if;
    if jsonb_typeof(m) <> 'array' or jsonb_array_length(m) > 4 then
        raise exception 'A post can have up to 4 pictures or 1 video.';
    end if;
    for item in select * from jsonb_array_elements(m) loop
        if item ->> 'type' = 'image' then
            images := images + 1;
            if coalesce(item ->> 'path', '') !~ ('^' || uid::text || '/[0-9a-f-]{36}\.jpg$') then
                raise exception 'A picture in this post isn''t yours.';
            end if;
        elsif item ->> 'type' = 'video' then
            videos := videos + 1;
            if coalesce(item ->> 'path', '') !~ ('^' || uid::text || '/[0-9a-f-]{36}\.mp4$') then
                raise exception 'The video in this post isn''t yours.';
            end if;
            if item ->> 'poster' is not null and (item ->> 'poster' !~ ('^' || uid::text || '/[0-9a-f-]{36}\.jpg$')
                or not exists (select 1 from storage.objects o where o.bucket_id = 'media' and o.name = item ->> 'poster')) then
                raise exception 'The video''s poster picture didn''t upload. Add the video again.';
            end if;
        else
            raise exception 'Unknown media type.';
        end if;
        if not exists (select 1 from storage.objects o where o.bucket_id = 'media' and o.name = item ->> 'path') then
            raise exception 'An upload didn''t finish. Remove it and add it again.';
        end if;
        clean := clean || jsonb_build_array(jsonb_build_object(
            'type', item ->> 'type', 'path', item ->> 'path',
            'w', least(greatest(coalesce((item ->> 'w')::int, 0), 0), 10000),
            'h', least(greatest(coalesce((item ->> 'h')::int, 0), 0), 10000),
            'poster', item ->> 'poster'));
    end loop;
    if videos > 1 or (videos = 1 and images > 0) then
        raise exception 'A post can have up to 4 pictures or 1 video, not both.';
    end if;
    if p_kind = 'question' and char_length(btrim(coalesce(p_title, ''))) < 5 then
        raise exception 'Give your question a title (5 characters or more).';
    end if;
    insert into public.threads (author_id, kind, category, title, body, media, setup)
    values (uid, coalesce(p_kind, 'post'), p_category,
            case when p_kind = 'question' then btrim(p_title) else null end,
            btrim(coalesce(p_body, '')), clean, nullif(btrim(coalesce(p_setup, '')), ''))
    returning id into new_id;
    return new_id;
end $$;

create function public.create_comment(p_post bigint, p_body text) returns bigint
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
    t public.threads;
    new_id bigint;
begin
    select * into t from public.threads where id = p_post for update;
    if not found or (t.hidden and not public._is_admin()) then
        raise exception 'This post was deleted or hidden.';
    end if;
    if (select count(*) from public.replies where author_id = uid and created_at > now() - interval '1 hour') >= 60 then
        raise exception 'You can comment 60 times per hour. Try again later.';
    end if;
    insert into public.replies (thread_id, author_id, body) values (p_post, uid, btrim(p_body)) returning id into new_id;
    update public.threads set reply_count = reply_count + 1, last_activity = now() where id = p_post;
    return new_id;
end $$;

create function public.edit_post(p_id bigint, p_category text, p_title text, p_body text) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
begin
    update public.threads
    set category = p_category,
        title = case when kind = 'question' then btrim(p_title) else null end,
        body = btrim(coalesce(p_body, '')),
        edited_at = now()
    where id = p_id and author_id = uid;
    if not found then raise exception 'You can only edit your own posts.'; end if;
end $$;

create function public.edit_comment(p_id bigint, p_body text) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
begin
    update public.replies set body = btrim(p_body), edited_at = now() where id = p_id and author_id = uid;
    if not found then raise exception 'You can only edit your own comments.'; end if;
end $$;

-- Authors delete their own posts (a banned author can still delete). Moderators delete anything.
-- Returns the post's media paths so the author's app can delete those files too.
create function public.delete_post(p_id bigint) returns json
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    m jsonb;
begin
    if auth.uid() is null then raise exception 'Sign in with Discord first.'; end if;
    delete from public.threads where id = p_id and (author_id = auth.uid() or public._is_admin()) returning media into m;
    if m is null then raise exception 'You can only delete your own posts.'; end if;
    delete from public.reports where kind = 'thread' and target_id = p_id;
    return coalesce((select json_agg(x) from (
        select e ->> 'path' as x from jsonb_array_elements(m) e
        union all
        select e ->> 'poster' from jsonb_array_elements(m) e where e ->> 'poster' is not null) f), '[]'::json);
end $$;

create function public.delete_comment(p_id bigint) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    tid bigint;
begin
    if auth.uid() is null then raise exception 'Sign in with Discord first.'; end if;
    delete from public.replies where id = p_id and (author_id = auth.uid() or public._is_admin()) returning thread_id into tid;
    if tid is null then raise exception 'You can only delete your own comments.'; end if;
    update public.threads set reply_count = greatest(reply_count - 1, 0) where id = tid;
    delete from public.reports where kind = 'reply' and target_id = p_id;
end $$;

-- ------------------------------------------------------------------ likes, solutions, reports

create function public.like_post(p_post bigint, p_like boolean) returns int
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
    t public.threads;
    n int;
begin
    select * into t from public.threads where id = p_post;
    if not found or t.hidden then raise exception 'This post was deleted or hidden.'; end if;
    if p_like then
        insert into public.post_likes (thread_id, user_id) values (p_post, uid) on conflict do nothing;
    else
        delete from public.post_likes where thread_id = p_post and user_id = uid;
    end if;
    select count(*) into n from public.post_likes where thread_id = p_post;
    update public.threads set like_count = n where id = p_post;
    return n;
end $$;

create function public.like_comment(p_comment bigint, p_like boolean) returns int
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
    r public.replies;
    t public.threads;
    n int;
begin
    select * into r from public.replies where id = p_comment;
    select * into t from public.threads where id = r.thread_id;
    if r.id is null or r.hidden or t.hidden then raise exception 'This comment was deleted or hidden.'; end if;
    if p_like then
        insert into public.votes (reply_id, user_id) values (p_comment, uid) on conflict do nothing;
    else
        delete from public.votes where reply_id = p_comment and user_id = uid;
    end if;
    select count(*) into n from public.votes where reply_id = p_comment;
    update public.replies set score = n where id = p_comment;
    return n;
end $$;

-- The person who asked picks the comment that solved it (null clears it).
create function public.mark_solution(p_post bigint, p_comment bigint) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
begin
    if p_comment is not null and not exists (select 1 from public.replies where id = p_comment and thread_id = p_post and not hidden) then
        raise exception 'That comment isn''t on this post.';
    end if;
    update public.threads set solved_reply_id = p_comment where id = p_post and author_id = uid and kind = 'question';
    if not found then raise exception 'Only the person who asked can mark the solution.'; end if;
end $$;

-- Three reports from different people hide a post or comment until a moderator looks at it.
create function public.report(p_kind text, p_id bigint, p_reason text default '') returns void
language plpgsql security definer set search_path = public, pg_temp as $$
declare
    uid uuid := public._poster();
    owner uuid;
begin
    if (select count(*) from public.reports where reporter_id = uid and created_at > now() - interval '1 hour') >= 20 then
        raise exception 'You can send 20 reports per hour. Try again later.';
    end if;
    if p_kind = 'thread' then
        select author_id into owner from public.threads where id = p_id;
    elsif p_kind = 'reply' then
        select author_id into owner from public.replies where id = p_id;
    else
        raise exception 'Unknown report type.';
    end if;
    if owner is null then raise exception 'This was already deleted.'; end if;
    if owner = uid then raise exception 'You can''t report your own post.'; end if;
    insert into public.reports (kind, target_id, reporter_id, reason)
    values (p_kind, p_id, uid, left(btrim(coalesce(p_reason, '')), 300))
    on conflict (kind, target_id, reporter_id) do nothing;
    if (select count(distinct reporter_id) from public.reports where kind = p_kind and target_id = p_id and not resolved) >= 3 then
        if p_kind = 'thread' then
            update public.threads set hidden = true where id = p_id;
        else
            update public.replies set hidden = true where id = p_id;
        end if;
    end if;
end $$;

-- Comments by other people on the caller's posts, since a time (Laggy before 2.1).
create function public.notifications(p_since timestamptz) returns json
language sql stable security definer set search_path = public, pg_temp as $$
    select coalesce(json_agg(x order by x.created_at desc), '[]'::json) from (
        select r.id as comment_id, t.id as post_id,
               left(coalesce(t.title, nullif(t.body, ''), 'your post'), 80) as post_text,
               left(r.body, 120) as text, p.name as author, p.avatar_url as author_avatar, r.created_at
        from public.replies r
        join public.threads t on t.id = r.thread_id
        join public.profiles p on p.id = r.author_id
        where t.author_id = auth.uid() and r.author_id <> auth.uid() and not r.hidden
          and r.created_at > coalesce(p_since, now() - interval '7 days')
        order by r.created_at desc
        limit 20
    ) x
$$;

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

-- ------------------------------------------------------------------ moderation (moderators only)

-- Hidden posts and comments, and those with open reports.
create function public.admin_queue() returns json
language plpgsql stable security definer set search_path = public, pg_temp as $$
declare
    result json;
begin
    if not public._is_admin() then raise exception 'Moderators only.'; end if;
    select coalesce(json_agg(x order by x.reports desc, x.created_at desc), '[]'::json) into result from (
        select 'thread' as kind, t.id, t.id as thread_id,
               left(coalesce(t.title, nullif(t.body, ''), '(pictures or video only)'), 200) as text,
               jsonb_array_length(t.media) as media_count,
               t.author_id, p.name as author, p.banned as author_banned, t.hidden, t.created_at,
               (select count(*) from public.reports rp where rp.kind = 'thread' and rp.target_id = t.id and not rp.resolved) as reports,
               (select string_agg(nullif(rp.reason, ''), ' | ') from public.reports rp where rp.kind = 'thread' and rp.target_id = t.id and not rp.resolved) as reasons
        from public.threads t join public.profiles p on p.id = t.author_id
        where t.hidden or exists (select 1 from public.reports rp where rp.kind = 'thread' and rp.target_id = t.id and not rp.resolved)
        union all
        select 'reply', r.id, r.thread_id, left(r.body, 200), 0, r.author_id, p.name, p.banned, r.hidden, r.created_at,
               (select count(*) from public.reports rp where rp.kind = 'reply' and rp.target_id = r.id and not rp.resolved),
               (select string_agg(nullif(rp.reason, ''), ' | ') from public.reports rp where rp.kind = 'reply' and rp.target_id = r.id and not rp.resolved)
        from public.replies r join public.profiles p on p.id = r.author_id
        where r.hidden or exists (select 1 from public.reports rp where rp.kind = 'reply' and rp.target_id = r.id and not rp.resolved)
        limit 100
    ) x;
    return result;
end $$;

-- Hide or show a post or comment. Either way its open reports count as reviewed.
create function public.admin_set_hidden(p_kind text, p_id bigint, p_hidden boolean) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
begin
    if not public._is_admin() then raise exception 'Moderators only.'; end if;
    if p_kind = 'thread' then
        update public.threads set hidden = p_hidden where id = p_id;
    elsif p_kind = 'reply' then
        update public.replies set hidden = p_hidden where id = p_id;
    else
        raise exception 'Unknown post type.';
    end if;
    update public.reports set resolved = true where kind = p_kind and target_id = p_id;
end $$;

create function public.admin_ban(p_user uuid, p_banned boolean) returns void
language plpgsql security definer set search_path = public, pg_temp as $$
begin
    if not public._is_admin() then raise exception 'Moderators only.'; end if;
    if p_user = auth.uid() then raise exception 'You can''t ban yourself.'; end if;
    update public.profiles set banned = p_banned where id = p_user and not is_admin;
    if not found then raise exception 'User not found, or a moderator.'; end if;
end $$;

-- ------------------------------------------------------------------ who may call what

-- Postgres lets everyone execute new functions by default: take that away, then allow the public API only.
revoke execute on all functions in schema public from public, anon, authenticated;

grant execute on function public.feed(text, text, timestamptz, bigint, int) to anon, authenticated;
grant execute on function public.get_post(bigint) to anon, authenticated;
grant execute on function public.comments(bigint) to anon, authenticated;
grant execute on function public.me() to authenticated;
grant execute on function public.create_post(text, text, text, text, jsonb, text) to authenticated;
grant execute on function public.create_comment(bigint, text) to authenticated;
grant execute on function public.edit_post(bigint, text, text, text) to authenticated;
grant execute on function public.edit_comment(bigint, text) to authenticated;
grant execute on function public.delete_post(bigint) to authenticated;
grant execute on function public.delete_comment(bigint) to authenticated;
grant execute on function public.like_post(bigint, boolean) to authenticated;
grant execute on function public.like_comment(bigint, boolean) to authenticated;
grant execute on function public.mark_solution(bigint, bigint) to authenticated;
grant execute on function public.report(text, bigint, text) to authenticated;
grant execute on function public.notifications(timestamptz) to authenticated;
grant execute on function public.activity(int) to authenticated;
grant execute on function public.admin_queue() to authenticated;
grant execute on function public.admin_set_hidden(text, bigint, boolean) to authenticated;
grant execute on function public.admin_ban(uuid, boolean) to authenticated;
-- The storage upload policy calls this as the uploading user.
grant execute on function public._can_upload() to authenticated;

-- Make yourself the moderator after your first Discord sign-in in Laggy (find your id in Authentication > Users):
--   update public.profiles set is_admin = true where id = '<your user id>';
