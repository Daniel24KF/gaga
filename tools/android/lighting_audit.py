#!/usr/bin/env python3
"""Audit lighting in a reconstructed Unity project.

The device says the trees look badly lit. Reconstructed projects lose three things
that make foliage look wrong, and all three are checkable from the assets:

  1. lightmaps      - .exr textures and a LightingData asset, referenced by GUID.
                      Missing -> flat ambient lighting, which no added AO can fake.
  2. shaders        - a material whose m_Shader GUID resolves to nothing renders with
                      a fallback. Looks like "bad lighting", is actually a broken link.
  3. colour space   - Gamma project with Linear-authored art washes out.

Printed as one line for a GitHub annotation, plus a short breakdown.
"""
import argparse
import os
import re
import sys
from collections import Counter

SHADER_REF = re.compile(r"m_Shader:\s*\{[^}]*guid:\s*([0-9a-fA-F]{32})")
BUILTIN = "0000000000000000f000000000000000"


def guid_of(meta_path):
    try:
        with open(meta_path, "r", encoding="utf-8", errors="replace") as handle:
            for _ in range(6):
                line = handle.readline()
                if line.startswith("guid:"):
                    return line.split(":", 1)[1].strip()
    except OSError:
        pass
    return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--project", default=None, help="project root, for ProjectSettings")
    parser.add_argument("--top", type=int, default=5)
    args = parser.parse_args()

    assets = args.assets
    if not os.path.isdir(assets):
        print("light_audit: no Assets directory")
        return 0

    lightmap_bytes = 0
    lightmaps = 0
    lighting_data = 0
    scene_probes = 0
    occlusion_data = 0
    scene_occlusion = 0
    scene_lights = 0
    materials = 0
    shaders = 0
    broken = Counter()
    broken_examples = []

    known_shaders = set()
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if name.endswith(".shader") or name.endswith(".shadergraph"):
                meta = os.path.join(root, name + ".meta")
                if os.path.exists(meta):
                    value = guid_of(meta)
                    if value:
                        known_shaders.add(value)
                shaders += 1

    for root, _dirs, files in os.walk(assets):
        lowered_root = root.lower()
        for name in files:
            lower = name.lower()
            path = os.path.join(root, name)

            if lower.endswith((".exr", ".hdr")):
                try:
                    lightmap_bytes += os.path.getsize(path)
                except OSError:
                    pass
                if "lightmap" in lower or "lightmap" in lowered_root:
                    lightmaps += 1

            if lower.endswith(".asset") and "lighting" in lower:
                lighting_data += 1

            if "occlusioncullingdata" in lower:
                occlusion_data += 1

            if lower.endswith((".unity", ".prefab")):
                try:
                    with open(path, "r", encoding="utf-8", errors="replace") as handle:
                        text = handle.read()
                except OSError:
                    continue
                scene_probes += text.count("ReflectionProbe:")
                if "OcclusionCullingSettings" in text or "m_OcclusionBakeSettings" in text:
                    scene_occlusion += 1
                scene_lights += text.count("Light:")
                continue

            if lower.endswith(".mat"):
                materials += 1
                try:
                    with open(path, "r", encoding="utf-8", errors="replace") as handle:
                        text = handle.read(4000)
                except OSError:
                    continue
                match = SHADER_REF.search(text)
                if not match:
                    broken["no-shader-line"] += 1
                    if len(broken_examples) < args.top:
                        broken_examples.append(os.path.relpath(path, assets))
                    continue
                value = match.group(1).lower()
                if value == BUILTIN or value in known_shaders:
                    continue
                broken[value] += 1
                if len(broken_examples) < args.top:
                    broken_examples.append(os.path.relpath(path, assets))

    colour_space = "unknown"
    if args.project:
        settings = os.path.join(args.project, "ProjectSettings", "ProjectSettings.asset")
        try:
            with open(settings, "r", encoding="utf-8", errors="replace") as handle:
                for line in handle:
                    if "m_ActiveColorSpace" in line:
                        colour_space = "linear" if line.strip().endswith("1") else "gamma"
                        break
        except OSError:
            pass

    broken_materials = sum(broken.values())
    print("light_audit: lightmaps=%d lightmapMB=%.1f lightingData=%d shaders=%d materials=%d "
          "brokenShaderRefs=%d probes=%d lights=%d occlusionData=%d scenesBakedForOcclusion=%d "
          "colourSpace=%s"
          % (lightmaps, lightmap_bytes / 1048576.0, lighting_data, shaders, materials,
             broken_materials, scene_probes, scene_lights, occlusion_data, scene_occlusion,
             colour_space))
    if broken_examples:
        print("light_audit: unresolved shader in %s" % ", ".join(broken_examples))
    return 0


if __name__ == "__main__":
    sys.exit(main())
