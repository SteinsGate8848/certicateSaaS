import { expect, test } from "@playwright/test";
import { mockJsonResponse } from "../helpers/api-mocks";
import { fakeJwt, TENANT_KEY } from "../helpers/auth-seed";
import { installShellMocks } from "../helpers/shell-mocks";

test("only the finished Google button is visible while its frame loads", async ({ page }) => {
  await mockJsonResponse(page, "**/api/v1/identity/token/google/config", { clientId: "test-client" });
  let releaseFrame!: () => void;
  const frameResponse = new Promise<void>(resolve => { releaseFrame = resolve; });
  await page.route("**/test-google-frame", async route => {
    await frameResponse;
    await route.fulfill({ contentType: "text/html", body: "<button>Sign in with Google</button>" });
  });
  await page.route("https://accounts.google.com/gsi/client?hl=en", route => route.fulfill({
    contentType: "text/javascript",
    body: `window.google = { accounts: { id: {
      initialize() {},
      renderButton(target) {
        const provisional = document.createElement("div");
        provisional.setAttribute("role", "button");
        provisional.textContent = "Provisional label";
        const frame = document.createElement("iframe");
        frame.style.height = "0px";
        frame.onload = () => { provisional.remove(); frame.style.height = "32px"; };
        frame.src = "/test-google-frame";
        target.append(provisional, frame);
      }
    } } };`,
  }));
  await page.goto("/login", { waitUntil: "domcontentloaded" });
  const provisional = page.getByText("Provisional label", { exact: true });
  try {
    await expect(provisional).toBeAttached();
    await expect(provisional).toBeHidden();
  } finally {
    releaseFrame();
  }
  await expect(page.frameLocator('iframe[src="/test-google-frame"]').getByRole("button")).toBeVisible();
});

for (const isNew of [true, false]) {
  test(`Google signs a ${isNew ? "new" : "returning"} user straight into their workspace`, async ({ page }) => {
    // The workspace must never send this test's synthetic JWT to a running local API.
    await page.route("**/api/v1/**", request => request.abort());
    await installShellMocks(page);
    await mockJsonResponse(page, "**/config.json", { apiBase: "", defaultTenant: "root" });
    const route = "**/api/v1/identity/token/google";
    await mockJsonResponse(page, route + "/config", { clientId: "test-client" });
    await page.route("https://accounts.google.com/gsi/client?hl=en", request => request.fulfill({
      contentType: "text/javascript",
      body: `window.google = {accounts:{id:{
        initialize(options) { this.callback = options.callback },
        renderButton(target, options) {
          if (options.locale !== "en" || options.text !== "signin_with") throw new Error("Expected English sign-in text");
          const button = document.createElement("button");
          button.style.width = options.width + "px";
          button.textContent = options.size === "medium" ? "Sign in with Google" : "Sign in as returning user";
          button.onclick = () => this.callback({credential:"test-sdk-credential"});
          target.appendChild(button);
        }
      }}};`,
    }));
    let preparations = 0;
    await page.route(route + "/workspace", async request => {
      expect(request.request().postDataJSON()).toEqual({ credential: "test-sdk-credential" });
      preparations++;
      await request.fulfill({ json: { tenantId: "new-workspace", status: isNew && preparations === 1 ? "Pending" : "Completed" } });
    });
    await mockJsonResponse(page, route + "/issue", {
      accessToken: fakeJwt({ sub: "owner", tenant: "new-workspace", exp: Math.floor(Date.now()/1000) + 3600 }),
      refreshToken: "test-refresh",
    });
    await page.goto("/login");
    const google = page.getByRole("button", { name: "Sign in with Google", exact: true });
    const signIn = page.getByRole("button", { name: "Sign in", exact: true });
    await expect(google).toBeVisible();
    for (const width of [360, 1024]) {
      await page.setViewportSize({ width, height: 800 });
      await expect.poll(async () => {
        const [googleBox, signInBox] = await Promise.all([google.boundingBox(), signIn.boundingBox()]);
        return googleBox && signInBox ? Math.abs(googleBox.width - signInBox.width) : Infinity;
      }).toBeLessThanOrEqual(1);
    }
    const issue = page.waitForRequest(request => request.url().endsWith("/google/issue"));
    await google.click();
    if (isNew) await expect(page.getByRole("status").filter({ hasText: "Preparing your workspace" })).toBeVisible();
    expect((await issue).postDataJSON()).toEqual({ credential: "test-sdk-credential" });
    expect((await issue).headers().tenant).toBe("new-workspace");
    await expect.poll(() => page.evaluate(key => localStorage.getItem(key), TENANT_KEY)).toBe("new-workspace");
    await expect(page).not.toHaveURL(/\/login/);
  });
}
