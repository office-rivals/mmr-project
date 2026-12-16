# Changelog

## 2.2.1

- chore(deps): bump the tanstack-query group in /frontend with 2 updates
- chore(deps): bump the tanstack-router group in /frontend with 3 updates
- chore(deps-dev): bump vitest from 5.0.5 to 5.1.0 in /frontend
- chore(deps-dev): bump dotenv from 18.0.8 to 18.0.10 in /frontend
- chore(deps): bump dompurify from 3.4.17 to 3.5.1 in /frontend
- chore(deps-dev): bump cross-spawn from 7.0.6 to 7.1.2 in /frontend
- A player still in placement no longer shows a rating-over-time chart, peak rating or weekly rating change on their profile, matching the hidden current MMR.
- Show "—" instead of 0 for your MMR change this week when the week held only placement matches, and chart only ranked players on the statistics page.

## 2.2.0

- Show admins the matches played just before and after a flagged match in the same season, with likely duplicates marked, and let them delete the match from the report. Deleting a match now asks for its score to be typed, and puts every player who hasn't played since back to their rating from before the match, so a recalculation afterwards leaves every rating right. Adds `GET …/matches/{matchId}/neighbours`.

## 2.1.0

- Centre the home page leaderboard on the signed-in player, page the leaderboard 100 players at a time with a search by name, pinning the player's own row below a page they aren't on, and collapse the unranked list unless the player is on it.

## 2.0.0

- The React and TanStack Start app is now the official frontend, replacing the SvelteKit app. Self-hosters must set `CLERK_PUBLISHABLE_KEY` in place of `PUBLIC_CLERK_PUBLISHABLE_KEY`.

## 0.5.2

- Streak icons now grow with the streak (wins go from 🔥 to 🚀 at seven and 🐐 at eleven; losses from 🌧️ through ⛈️, ❄️ and ☃️ to 🪦 at thirteen), and the home leaderboard shows them after the wins or losses, as the original app does.

## 0.5.1

- The leaderboard shows a streak beside the player's name, so the wins and losses columns line up. In the installed app, pulling to refresh moves the page with your finger and says when to let go.
- Update TanStack Query to 5.105.0, lucide-react to 1.64.0 and shadcn to 4.23.0 in the beta, and pick up security fixes in transitive dependencies of both frontends.
- chore(deps): bump seroval from 1.6.9 to 1.6.12 in /frontend-beta

## 0.5.0

- Update React and React DOM to 19.3.1, Base UI to 1.9.0, TanStack Query to 5.104.3 and cn to 0.5.0.
- On phones, tapping a player slot on Submit match now opens a full-screen search, so typing no longer moves the page.
- The matches partner filters and the admin selects (match players, league format, member roles) now open the app's own styled list instead of the browser's, and the four note fields share one styled Textarea.
- Patch security advisories in zod, dompurify, vitest and ip-address, and update TanStack Router and Start in the beta.
- On phones the top and bottom bars are slimmer, and the queue and live-match status collapse into a pill in the top bar that opens on tap. A match found opens the accept dialog in the middle of the screen on any page.
- chore(deps): bump the tanstack-query group in /frontend-beta with 2 updates
- chore(deps-dev): bump shadcn from 4.21.3 to 4.21.4 in /frontend-beta
- chore(deps-dev): bump @types/node from 26.6.3 to 26.6.5 in /frontend-beta
- chore(deps-dev): bump dotenv from 18.0.6 to 18.0.7 in /frontend-beta
- chore(deps-dev): bump hono from 4.13.10 to 4.13.13 in /frontend-beta
- fix(frontend-beta): update dompurify and zod past new advisories
- chore(deps-dev): bump @vitejs/plugin-react from 6.1.1 to 6.1.2 in /frontend-beta
- On an iPhone with the app installed to the home screen, pages now start right below the top bar instead of leaving a gap the height of the status bar.

## 0.4.0

- The show-MMR toggles, the winner and score pickers, and the random-teams mode tabs now use shared Switch, ToggleGroup and Tabs components, so they work with arrow keys. The league page's MMR checkbox is now a switch, like the matches page's.
- On phones, the Teams touch draw now fills the whole screen with smaller finger markers numbered by team, and the matchmaking queue card no longer appears on Teams.

## 0.3.0

- Follow the redesign's labels and layout: "Live now" and "Report result" for live matches, "Looks right?" before submitting, the top of the standings on Home, Profile in the sidebar, and a new rating chart on profiles.
- Keep the bottom bar steady while scrolling on phones.
- Stop the matches page dropping or repeating matches after a refresh, and let a match submit when the browser blocks storage.
- Fix picking a player or season by tapping on iPhones, where the list closed without selecting anything. Both pickers are now built on shadcn's Combobox and Select.
- Draw the home leaderboard sparklines as the same lightweight trend lines as Standings, and start loading fonts sooner.

## 0.2.1

- Fix leaderboard sparklines staying blank after navigating away and back.

## 0.2.0

- Run the frontend-beta container on Node 26 (`node:26-bookworm-slim`) instead of Node 24.
- chore(deps): bump the tanstack-query group across 1 directory with 2 updates
- chore(deps): bump @tanstack/react-start from 1.168.59 to 1.168.60 in /frontend-beta
- chore(deps): bump @tanstack/react-router from 1.170.40 to 1.170.41 in /frontend-beta
- chore(deps-dev): bump vite from 8.3.1 to 8.3.3 in /frontend-beta
- chore(deps-dev): bump shadcn from 4.21.0 to 4.21.3 in /frontend-beta
- chore(deps-dev): bump pixelmatch from 7.2.0 to 8.0.0 in /frontend-beta
- chore(deps): bump @carbon/charts-react from 1.27.20 to 1.27.21 in /frontend-beta
- chore(deps-dev): bump dotenv from 18.0.4 to 18.0.6 in /frontend-beta
- Let members claim the player their matches were recorded under from the organization page, and follow the request until a moderator decides it.
- Redesign the beta frontend with a desktop sidebar, a live matchmaking bar, and new layouts for home, leaderboard, matches, submit, matchmaking, random teams and player profiles. Add dedicated leaderboard and matches pages, with Form and This week sorts, teammate and opponent filters, and a rematch shortcut on submit.

## 0.1.1

- chore(deps): bump seroval and solid-js in /frontend-beta
- chore(deps-dev): bump @modelcontextprotocol/sdk from 1.30.1 to 1.32.1 in /frontend-beta
- chore(deps): bump @clerk/tanstack-react-start from 1.6.1 to 1.7.1 in /frontend-beta
- chore(deps): bump lucide-react from 1.48.0 to 1.55.0 in /frontend-beta

## 0.1.0

- Add the React beta frontend with shared Clerk sign-in and the existing organization, league, match, and admin workflows. Ship a standalone container with consistent date rendering across timezones and `/health`, `APP_ORIGIN`, and `CLERK_AUTHORIZED_PARTIES` configuration.
