import { expect, test } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installShellMocks } from "../helpers/shell-mocks";

for (const width of [320, 700, 1280]) {
  test(`long account details fit the sign-out dialog at ${width}px`, async ({ page }) => {
    const tenant = "g-0123456789abcdef0123456789abcdef";
    await page.setViewportSize({ width, height: 820 });
    await seedAuthedSession(page, {
      ...TEST_USER, tenant, firstName: tenant.toUpperCase(), lastName: "Admin",
      email: "a-long-account-name-for-sign-out@example.org",
    });
    await installShellMocks(page);
    await page.goto("/settings/profile");

    const menu = page.getByRole("button", { name: "Open profile menu" });
    async function openDialog() {
      await menu.click();
      await page.getByRole("menuitem", { name: "Sign out" }).click();
    }
    await openDialog();
    const dialog = page.getByRole("dialog", { name: "Sign out of fullstackhero?" });
    await expect(dialog.getByText(tenant, { exact: true })).toBeVisible();
    expect(await dialog.evaluate(el => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(1);
    await dialog.getByRole("button", { name: "Cancel" }).click();
    await expect(dialog).toBeHidden();
    await openDialog();
    await dialog.getByRole("button", { name: "Sign out", exact: true }).click();
    await expect(page).toHaveURL(/\/login/);
  });
}
