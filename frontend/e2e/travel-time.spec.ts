import { expect, test, type Locator, type Page } from '@playwright/test';
import { readFileSync } from 'node:fs';
import type { Coordinate, SnapResult, TravelTimeResult } from '../src/lib/api';

const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/network.json', import.meta.url), 'utf8'));
const api = process.env.E2E_API_URL!;

// Leaflet's documented EPSG:3857 projection at the real map's initial centre.
// No app globals or test-only map hooks: place pins through actual mouse clicks.
function pixel(at: Coordinate, width: number, height: number) {
  const scale = 256 * 2 ** 14;
  const project = (point: Coordinate) => ({
    x: scale * (point.lon + 180) / 360,
    y: scale * (1 - Math.log(Math.tan(Math.PI / 4 + point.lat * Math.PI / 360)) / Math.PI) / 2,
  });
  const centre = project({ lat: 39.93, lon: 116.4 });
  const target = project(at);
  return { x: target.x - Math.round(centre.x - width / 2), y: target.y - Math.round(centre.y - height / 2) };
}

async function pinAnchor(pin: Locator, map: Locator) {
  const marker = await pin.boundingBox();
  const bounds = await map.boundingBox();
  expect(marker).not.toBeNull();
  expect(bounds).not.toBeNull();
  // Leaflet positions the icon's anchor, not its CSS border-box centre.
  const anchor = await pin.evaluate(element => {
    const style = getComputedStyle(element);
    return { x: -parseFloat(style.marginLeft), y: -parseFloat(style.marginTop) };
  });
  return { x: marker!.x + anchor.x - bounds!.x, y: marker!.y + anchor.y - bounds!.y };
}

async function placePin(page: Page, which: 'origin' | 'destination', input: Coordinate, expected: Coordinate, roadId: string) {
  const map = page.locator('.leaflet-container');
  const bounds = (await map.boundingBox())!;
  const click = pixel(input, bounds.width, bounds.height);
  const snapped = page.waitForResponse(response => response.url().startsWith(`${api}/snap?`) && response.request().method() === 'GET');
  await map.click({ position: click });
  const response = await snapped;
  expect(response.status()).toBe(200);
  const result: SnapResult = await response.json();
  expect(result.road_id).toBe(roadId);
  expect(result.point.lat).toBeCloseTo(expected.lat, 5);
  // Browser mouse events are integer pixels; allow sub-pixel geographic rounding.
  expect(result.point.lon).toBeCloseTo(expected.lon, 3);
  expect(result.distance_m).toBeGreaterThan(100);
  await expect(page.locator(`#${which}`)).toHaveValue(result.road_name);
  const pin = page.locator(`.pin-${which}`);
  await expect(pin).toBeVisible();
  const projected = pixel(result.point, bounds.width, bounds.height);
  await expect.poll(async () => {
    const actual = await pinAnchor(pin, map);
    return Math.hypot(actual.x - projected.x, actual.y - projected.y);
  }).toBeLessThan(2);
  const actual = await pinAnchor(pin, map);
  expect(Math.abs(actual.y - click.y)).toBeGreaterThan(10); // pin moved onto the road
  return result.point;
}

test('snaps map pins and draws a real route with ML travel time, distance and source', async ({ page }) => {
  // Only decorative external tiles are intercepted. All own API calls hit the test stack.
  await page.route('https://*.tile.openstreetmap.org/**', route => route.fulfill({
    contentType: 'image/svg+xml',
    body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"/>',
  }));
  const roads = page.waitForResponse(`${api}/roads`);
  const places = page.waitForResponse(`${api}/places`);
  await page.goto('/');
  expect((await roads).status()).toBe(200);
  expect((await places).status()).toBe(200);
  await expect(page.getByRole('heading', { name: 'Travel time in Beijing' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Calculate travel time' })).toBeDisabled();
  for (const zoom of [12, 13, 14]) {
    await page.getByRole('button', { name: 'Zoom in', exact: true }).click();
    // Zoom animation starts on a future frame. Wait for the target level first;
    // checking only for absence of the animation class can pass before it starts.
    await expect.poll(() => page.locator('.leaflet-tile').evaluateAll((tiles, level) =>
      tiles.some(tile => new URL((tile as HTMLImageElement).src).pathname.startsWith(`/${level}/`)), zoom)).toBe(true);
    await expect(page.locator('.leaflet-zoom-anim')).toHaveCount(0);
  }
  const origin = await placePin(page, 'origin', fixture.origin, fixture.snapped_origin, '0');
  const destination = await placePin(page, 'destination', fixture.destination, fixture.snapped_destination, '2');
  await page.getByLabel('Departure').fill(fixture.departures[0].time.slice(0, 16));
  const calculated = page.waitForResponse(response => response.url() === `${api}/travel-time` && response.request().method() === 'POST');
  await page.getByRole('button', { name: 'Calculate travel time' }).click();
  const response = await calculated;
  expect(response.status()).toBe(200);
  const sent = response.request().postDataJSON();
  expect(sent.origin).toEqual(origin);
  expect(sent.destination).toEqual(destination);
  expect(sent.departure_time).toBe('2026-12-01T08:30');
  const result: TravelTimeResult = await response.json();
  expect(result.segments.map(segment => segment.segment_id)).toEqual(['0', '1', '2']);
  expect(result.segments[0]!.from_fraction).toBeCloseTo(0.5, 2);
  expect(result.segments[2]!.to_fraction).toBeCloseTo(0.5, 2);
  expect(result.route).toHaveLength(fixture.route.length);
  expect(result.distance_km).toBeCloseTo(fixture.distance_km, 1);
  expect(Math.abs(result.travel_time_seconds - fixture.departures[0].seconds)).toBeLessThanOrEqual(2);
  expect(result.time_source).toBe('ml');
  expect(result.ml_model).toBe(fixture.model);
  await expect(page.locator('.result')).toContainText('8 min');
  await expect(page.locator('.result')).toContainText(`(${result.distance_km} km)`);
  await expect(page.locator('.source')).toHaveText(`Predicted by the ML model (${fixture.model}) for the chosen departure time.`);
  await expect(page.locator('.error')).toHaveCount(0);

  // Verify the visible SVG actually follows every returned geometry point, including
  // the curve, instead of only asserting a response or the presence of any SVG path.
  const route = page.locator('path[stroke="#e8590c"]');
  await expect(route).toBeVisible();
  await expect(route).toHaveAttribute('d', /L/);
  const screenPoints = await route.evaluate(element => {
    const path = element as SVGPathElement;
    const matrix = path.getScreenCTM()!;
    const numbers = path.getAttribute('d')!.match(/-?\d+(?:\.\d+)?/g)!.map(Number);
    const points = [];
    for (let i = 0; i < numbers.length; i += 2) {
      const p = new DOMPoint(numbers[i], numbers[i + 1]).matrixTransform(matrix);
      points.push({ x: p.x, y: p.y });
    }
    return points;
  });
  expect(screenPoints).toHaveLength(result.route.length);
  const bounds = (await page.locator('.leaflet-container').boundingBox())!;
  result.route.forEach((point, index) => {
    const projected = pixel(point, bounds.width, bounds.height);
    expect(screenPoints[index]!.x - bounds.x).toBeCloseTo(projected.x, 0);
    expect(screenPoints[index]!.y - bounds.y).toBeCloseTo(projected.y, 0);
  });
});
