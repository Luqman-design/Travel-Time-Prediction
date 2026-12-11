<!--
  Rejsetid i Beijing: vælg start og destination ved at klikke på kortet (eller trække pins).
  Hver pin snappes til den nærmeste vej, og vejens navn skrives i feltet.
-->
<script lang="ts">
  import { onMount } from 'svelte';
  import RouteMap from './lib/RouteMap.svelte';
  import {
    getPlaces, getRoads, getTravelTime, snapToRoad,
    type Coordinate, type Place, type Road, type TravelTimeResult,
  } from './lib/api';

  type Which = 'origin' | 'destination';
  type Pin = { at: Coordinate; roadName: string };

  let roads = $state<Road[]>([]);
  let places = $state<Place[]>([]);
  let pins = $state<Record<Which, Pin | null>>({ origin: null, destination: null });
  /** Den pin, som næste klik på kortet sætter. */
  let active = $state<Which>('origin');
  let departureTime = $state('2026-11-25T08:30');
  let result = $state<TravelTimeResult | null>(null);
  let error = $state<string | null>(null);
  let loading = $state(false);

  const message = (e: unknown) => (e instanceof Error ? e.message : String(e));

  onMount(async () => {
    try {
      [roads, places] = await Promise.all([getRoads(), getPlaces()]);
    } catch (e) {
      error = `Could not load map data from the backend. Is it running? (${message(e)})`;
    }
  });

  async function placePin(which: Which, at: Coordinate) {
    error = null;
    result = null;
    try {
      const snapped = await snapToRoad(at);
      pins[which] = { at: snapped.point, roadName: snapped.road_name };
      // Efter start er sat, går næste klik til destinationen
      if (which === 'origin' && !pins.destination) active = 'destination';
    } catch (e) {
      error = `Could not find the nearest road: ${message(e)}`;
      // Sæt pin'en tilbage, hvis den blev trukket et sted hen, vi ikke kunne snappe
      if (pins[which]) pins[which] = { ...pins[which] };
    }
  }

  function choosePlace(which: Which, event: Event) {
    const select = event.currentTarget as HTMLSelectElement;
    const place = places.find((p) => p.name === select.value);
    select.value = '';
    if (place) placePin(which, place.location);
  }

  function clearPins() {
    pins = { origin: null, destination: null };
    active = 'origin';
    result = null;
    error = null;
  }

  async function calculate() {
    if (!pins.origin || !pins.destination) return;
    loading = true;
    error = null;
    result = null;
    try {
      result = await getTravelTime(pins.origin.at, pins.destination.at, departureTime);
    } catch (e) {
      error = message(e);
    } finally {
      loading = false;
    }
  }

  const fields: { which: Which; label: string; placeholder: string }[] = [
    { which: 'origin', label: 'From (A)', placeholder: 'Click the map to set the start' },
    { which: 'destination', label: 'To (B)', placeholder: 'Click the map to set the destination' },
  ];
</script>

<main>
  <section class="panel">
    <h1>Travel time in Beijing</h1>

    {#each fields as f (f.which)}
      <div class="field" class:active={active === f.which}>
        <label for={f.which}>{f.label}</label>
        <input
          id={f.which}
          readonly
          value={pins[f.which]?.roadName ?? ''}
          placeholder={f.placeholder}
          onfocus={() => (active = f.which)}
        />
        <select aria-label="Quick pick for {f.label}" onchange={(e) => choosePlace(f.which, e)}>
          <option value="">Or choose a known place…</option>
          {#each places as p (p.name)}<option value={p.name}>{p.name}</option>{/each}
        </select>
      </div>
    {/each}

    <p class="hint">
      The next click on the map sets <strong>{active === 'origin' ? 'start (A)' : 'destination (B)'}</strong>.
      Click a field to switch. Pins can be dragged.
    </p>

    <label class="field">Departure
      <input type="datetime-local" bind:value={departureTime} />
    </label>

    <div class="buttons">
      <button onclick={calculate} disabled={!pins.origin || !pins.destination || loading}>
        {loading ? 'Calculating…' : 'Calculate travel time'}
      </button>
      <button class="secondary" onclick={clearPins}>Clear</button>
    </div>

    {#if error}<p class="error">{error}</p>{/if}

    {#if result}
      <p class="result"><strong>{Math.round(result.travel_time_seconds / 60)} min</strong>
        ({result.distance_km} km)</p>
      <p class="source">
        {#if result.time_source === 'ml'}
          Predicted by the ML model ({result.ml_model}) for the chosen departure time.
        {:else}
          Static estimate: the ML service is not available, so the departure time is not used.
        {/if}
      </p>
    {/if}
  </section>

  <div class="map-wrap">
    <RouteMap
      {roads}
      origin={pins.origin?.at ?? null}
      destination={pins.destination?.at ?? null}
      route={result?.route ?? []}
      onclick={(at) => placePin(active, at)}
      onmove={placePin}
    />
  </div>
</main>

<style>
  main {
    display: grid;
    grid-template-columns: minmax(280px, 340px) 1fr;
    height: 100vh;
  }
  .panel {
    display: flex;
    flex-direction: column;
    gap: 0.9rem;
    padding: 1.25rem;
    overflow-y: auto;
    font-family: system-ui, sans-serif;
  }
  h1 { font-size: 1.4rem; margin: 0; }
  .field { display: grid; gap: 0.3rem; padding: 0.4rem; border-radius: 6px; border: 2px solid transparent; }
  .field.active { border-color: #4a6cf7; }
  input, select { padding: 0.4rem; }
  input[readonly] { cursor: pointer; background: #f6f7f9; }
  .hint { font-size: 0.85rem; color: #555; margin: 0; }
  .buttons { display: flex; gap: 0.5rem; }
  button { padding: 0.5rem 0.9rem; cursor: pointer; }
  .secondary { background: none; }
  .error { color: crimson; }
  .result { font-size: 1.2rem; margin-bottom: 0; }
  .source { font-size: 0.85rem; color: #555; margin-top: 0.25rem; }
  .map-wrap { min-height: 400px; }

  @media (max-width: 700px) {
    main { grid-template-columns: 1fr; height: auto; }
    .map-wrap { height: 60vh; }
  }
</style>
