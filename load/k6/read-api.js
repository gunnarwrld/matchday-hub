import http from "k6/http";
import { check, sleep } from "k6";

const baseUrl = __ENV.BASE_URL || "http://localhost:5189";

export const options = {
  vus: 5,
  duration: "30s",
};

export default function () {
  const health = http.get(`${baseUrl}/health`);
  check(health, { "health is 200": (r) => r.status === 200 });

  const matches = http.get(`${baseUrl}/v1/matches?page=1&pageSize=20`);
  check(matches, { "match list is 200": (r) => r.status === 200 });

  sleep(1);
}
