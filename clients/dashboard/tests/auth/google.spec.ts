import { expect, test } from "@playwright/test";
import { mockJsonResponse } from "../helpers/api-mocks";
import { fakeJwt, TENANT_KEY } from "../helpers/auth-seed";

for (const isNew of [true, false]) {
  test(`Google signs a ${isNew ? "new" : "returning"} user straight into their workspace`, async ({ page }) => {
    await mockJsonResponse(page, "**/config.json", { apiBase: "", defaultTenant: "root" });
    const route = "**/api/v1/identity/token/google";
    await mockJsonResponse(page, route + "/config", { clientId: "test-client" });
    await page.route("https://accounts.google.com/gsi/client", request => request.fulfill({
      contentType: "text/javascript",
      body: `window.google = {accounts:{id:{
        initialize(options) { this.callback = options.callback },
        renderButton(target) {
          const button = document.createElement("button");
          button.textContent = "Continue with Google";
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
    const issue = page.waitForRequest(request => request.url().endsWith("/google/issue"));
    await page.getByRole("button", { name: "Continue with Google" }).click();
    if (isNew) await expect(page.getByRole("status").filter({ hasText: "Preparing your workspace" })).toBeVisible();
    expect((await issue).postDataJSON()).toEqual({ credential: "test-sdk-credential" });
    expect((await issue).headers().tenant).toBe("new-workspace");
    await expect.poll(() => page.evaluate(key => localStorage.getItem(key), TENANT_KEY)).toBe("new-workspace");
    await expect(page).not.toHaveURL(/\/login/);
  });
}
