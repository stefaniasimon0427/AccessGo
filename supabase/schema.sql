-- Run in Supabase SQL Editor.
create extension if not exists pgcrypto;

create table if not exists public.profiles (
  id uuid primary key references auth.users(id) on delete cascade,
  full_name text,
  accessibility_preferences jsonb not null default '{}'::jsonb,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create table if not exists public.trips (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references auth.users(id) on delete cascade,
  origin text not null,
  destination text not null,
  mode text not null default 'mixed' check (mode in ('bus','metro','cab','walk','mixed')),
  accessibility_needs text[] not null default '{}',
  created_at timestamptz not null default now()
);
create index if not exists trips_user_created_idx on public.trips(user_id, created_at desc);

create table if not exists public.feedback (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references auth.users(id) on delete cascade,
  category text not null default 'other' check (category in ('accessibility','route','vehicle','app','other')),
  message text not null check (char_length(message) between 3 and 2000),
  created_at timestamptz not null default now()
);

create table if not exists public.alerts (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references auth.users(id) on delete cascade,
  title text not null,
  body text not null,
  severity text not null default 'info' check (severity in ('info','warning','critical')),
  read_at timestamptz,
  created_at timestamptz not null default now()
);

alter table public.profiles enable row level security;
alter table public.trips enable row level security;
alter table public.feedback enable row level security;
alter table public.alerts enable row level security;

-- Browser access is limited to a user's own rows. The backend service role bypasses RLS,
-- so the FastAPI handlers always scope queries/inserts to the authenticated user id.
create policy "profiles_select_own" on public.profiles for select to authenticated using (auth.uid() = id);
create policy "profiles_update_own" on public.profiles for update to authenticated using (auth.uid() = id) with check (auth.uid() = id);
create policy "trips_select_own" on public.trips for select to authenticated using (auth.uid() = user_id);
create policy "trips_insert_own" on public.trips for insert to authenticated with check (auth.uid() = user_id);
create policy "trips_delete_own" on public.trips for delete to authenticated using (auth.uid() = user_id);
create policy "feedback_insert_own" on public.feedback for insert to authenticated with check (auth.uid() = user_id);
create policy "alerts_select_own" on public.alerts for select to authenticated using (auth.uid() = user_id);

-- Automatically create profile rows on signup.
create or replace function public.handle_new_user()
returns trigger language plpgsql security definer set search_path = public
as $$
begin
  insert into public.profiles (id, full_name)
  values (new.id, coalesce(new.raw_user_meta_data->>'full_name', ''))
  on conflict (id) do nothing;
  return new;
end;
$$;
drop trigger if exists on_auth_user_created on auth.users;
create trigger on_auth_user_created after insert on auth.users
for each row execute procedure public.handle_new_user();
