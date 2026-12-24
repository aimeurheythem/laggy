# Connecting the Community page

The Community page talks to a Supabase project you own. Until `CommunityConfig.cs` has its two values, the page says "Community is coming" and makes no network calls.

## 1. Create the Supabase project

1. Sign up at supabase.com and create a project (the free plan is enough to start).
2. Free projects pause after 7 days with no traffic. Upgrade to Pro ($25/month) once people rely on it.

## 2. Create the database

1. Open SQL Editor > New query.
2. Paste all of `supabase-setup.sql` and run it once. It also creates the public `media` storage bucket for pictures and videos (50 MB per file, JPEG and MP4 only).
3. Updating from the first version (threads and replies)? Run the new file again. It rebuilds the posts, comments, likes and reports tables, so **every existing post is deleted**. Profiles and moderators stay.
4. Set up before Laggy 2.1? Paste and run `upgrade-notifications.sql` instead: it adds likes and replies to the notifications and **keeps every post**.

## 3. Turn on Discord sign-in

1. In the Discord Developer Portal, create an application. Under OAuth2, add the redirect URL Supabase shows you in step 2 below (it looks like `https://<project>.supabase.co/auth/v1/callback`).
2. In Supabase: Authentication > Sign In / Providers > Discord. Turn it on and paste the Discord client ID and secret.
3. In Supabase: Authentication > URL Configuration > Redirect URLs, add these five URLs exactly, one per line:
   `http://127.0.0.1:53682/callback`, `http://127.0.0.1:53683/callback`, `http://127.0.0.1:53684/callback`, `http://127.0.0.1:53685/callback`, `http://127.0.0.1:53686/callback`.
   Laggy listens on the first free one of these ports for the moment Discord sends the user back. Don't use a wildcard such as `http://127.0.0.1:*/callback`: a wildcard can also match addresses that send the sign-in code to another computer.
4. Turn off the providers you don't use (email sign-up included), so Discord is the only way in.

## 4. Point Laggy at the project

1. Supabase: Project Settings > API. Copy the Project URL and the `anon` public key.
2. Paste them into `Community/CommunityConfig.cs` (`Url`, `AnonKey`). The anon key is meant to be public; never put the `service_role` key in the app.
3. Build and open Community.

## 5. Make yourself the moderator

1. Sign in with Discord in Laggy once.
2. Supabase: Authentication > Users, copy your user id.
3. SQL Editor: `update public.profiles set is_admin = true where id = '<your user id>';`
4. Reopen Community: a Moderation button appears next to Sign out.

## What the server enforces

- Reading is open to everyone; posting, replying, voting and reporting need Discord sign-in.
- 5 new posts and 30 replies per hour per account, 20 reports per hour.
- A post or reply reported by 3 different people is hidden until a moderator shows or deletes it.
- Banned accounts can still read but can't post, reply, vote or report.
- Users edit and delete only their own posts. Only the asker marks the solution.
