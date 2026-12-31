import http from "k6/http";
import { check, sleep } from "k6";

const baseUrl = __ENV.BASE_URL || "http://localhost:5189";

export const options = {
  vus: 2,
  duration: "30s",
};

export default function () {
  const live = http.get(`${baseUrl}/v1/matches?status=Live`);
  check(live, { "live list is 200": (r) => r.status === 200 });

  let matchId = "";
  try {
    const body = live.json();
    const items = body.items || body.Items || [];
    if (items.length > 0) {
      matchId = items[0].id || items[0].Id || "";
    }
  } catch (e) {
    matchId = "";
  }

  if (matchId) {
    const events = http.get(`${baseUrl}/v1/matches/${matchId}/events`);
    check(events, { "live events is 200": (r) => r.status === 200 });
  }

  sleep(1);
}
