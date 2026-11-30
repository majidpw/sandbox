"""Human-readable conversion fidelity report (Markdown) from the pipeline's report dict."""


def _table(rows, headers):
    out = ['| ' + ' | '.join(headers) + ' |', '|' + '---|' * len(headers)]
    for r in rows:
        out.append('| ' + ' | '.join(str(c).replace('|', '/') for c in r) + ' |')
    return out


def markdown(r):
    L = [f"# Conversion fidelity report", '',
         f"- Status: **{r.get('status', '?').upper()}**", f"- Input: `{r.get('input')}`", f"- Output: `{r.get('output')}`",
         f"- Path: {r.get('path', '-')}", f"- Mode: {r.get('mode')}", f"- Converter: {r.get('converter')}", '']
    if r.get('status') != 'ok':
        L += ['## Error', '', '```', str(r.get('error', '')), '```', '']
        if r.get('traceback'):
            L += ['<details><summary>Traceback</summary>', '', '```', r['traceback'], '```', '</details>', '']
    v = r.get('validation') or {}
    if v:
        g = v.get('glb', {})
        L += ['## Measured results', '']
        L += _table([
            ['GLB vertices / triangles', f"{g.get('vertices')} / {g.get('triangles')}"],
            ['Skins / materials / morph targets', f"{g.get('skins')} / {g.get('materials')} / {g.get('morph_targets')}"],
            ['Max position round-trip error (GLB vs source, after normalization)', f"{v.get('max_position_roundtrip_error_m'):.2e} m" if v.get('max_position_roundtrip_error_m') is not None else '-'],
            ['Silhouette IoU front / side (source vs converted)', f"{v.get('silhouette_iou_front', '-')} / {v.get('silhouette_iou_side', '-')}"],
            ['Skin weights normalized', v.get('weights_normalized')],
            ['Within Quest triangle budget (300k)', v.get('triangles_within_quest_budget')],
            ['Secondary-motion (hair/cloth) bones', v.get('secondary_motion_bones')]], ['Check', 'Result']) + ['']
    sk = r.get('skeleton')
    if sk:
        L += ['## Skeleton and APK compatibility', '', f"Bones: {sk['bones']}. APK physics/pose compatible: **{sk['apk_physics_compatible']}**.", '']
        L += _table([[k, n or 'MISSING'] for k, n in {**sk['core_mapped'], **sk['extra_mapped']}.items()], ['APK role', 'Bone']) + ['']
    if r.get('apk_compatibility'):
        L += _table(list(r['apk_compatibility'].items()), ['APK system', 'Status']) + ['']
    if r.get('output_meshes'):
        L += ['## Meshes', ''] + _table([[m['name'], m['kind'], m['vertices'], m['weights'], m['morph_targets']] for m in r['output_meshes']],
                                        ['Mesh', 'Kind', 'Vertices', 'Weights', 'Morph targets']) + ['']
    if r.get('materials'):
        L += ['## Materials and textures', ''] + _table([[m['material'], m.get('diffuse_source_px', '-'), m.get('diffuse_output_px', '-'), m.get('normal_output_px', '-'),
                                                          m.get('alpha_mode'), m.get('approximated', '')] for m in r['materials']],
                                                         ['Material', 'Diffuse source px', 'Diffuse output px', 'Normal px', 'Alpha', 'Approximation']) + ['']
    if r.get('morphs'):
        mm = r['morphs']
        L += ['## Preset morphs', '', f"Applied: {len(mm['applied'])}, rejected: {len(mm['rejected'])}, unresolved: {len(mm['unresolved'])}", '']
        if mm['unresolved']:
            L += _table([[u['morph'], u['value'], u['reason']] for u in mm['unresolved'][:200]], ['Unresolved morph', 'Value', 'Reason']) + ['']
        for n in mm.get('formula_notes', [])[:50]:
            L.append(f'- {n}')
        L.append('')
    if r.get('preset_textures'):
        L += ['## Preset textures', ''] + _table([[t['region'], t['kind'], t['status'], t.get('reason', ', '.join(t.get('materials', [])))] for t in r['preset_textures']],
                                                 ['Region', 'Kind', 'Status', 'Detail']) + ['']
    if r.get('clothing_hair'):
        L += ['## Clothing and hair (preset)', '', r['clothing_hair']['status'], ''] + [f'- {i}' for i in r['clothing_hair']['preset_items']] + ['']
    if r.get('clothing_fit'):
        L += ['## Clothing fit', ''] + [f"- {c['mesh']}: {c['vertices_pushed_outside_body']} vertices moved outside the body surface" for c in r['clothing_fit']] + ['']
    if r.get('expressions'):
        L += ['## Facial expressions', '', 'Morph targets: ' + (', '.join(r['expressions']['morph_targets']) or 'none'), '']
    ai = r.get('ai')
    if ai:
        p = ai.get('plan') or {}
        L += ['## AI creator', '', f"Description: {ai.get('description')}"] + ([f"Reference picture: `{ai['reference_image']}`"] if ai.get('reference_image') else []) + [f"AI: {ai.get('backend')}",
              f"Catalog scanned: {ai.get('catalog')}"]
        if p:
            L += [f"Character: **{p.get('name')}** - {p.get('notes', '')}", f"Preset written: `{ai.get('preset')}`",
                  f"Base look: `{p.get('base_look') or 'default'}`; skin: `{p.get('skin') or 'from base'}`"]
            L += [f"- hair: `{h}`" for h in p.get('hair', [])] + [f"- clothing: `{c}`" for c in p.get('clothing', [])]
            L += [f"- morph {m['name']} = {m['value']}" for m in p.get('morphs', [])]
            if p.get('dropped'):
                L.append(f"Skipped (not installed): {', '.join(p['dropped'][:20])}")
        L.append('')
    a = r.get('auto')
    if a:
        L += ['## Automatic mode', '', f"Package: `{a.get('package')}`"]
        d = a.get('dependencies') or {}
        if d:
            L.append(f"Dependencies: {len(d.get('installed', []))} already installed, {len(d.get('downloaded', []))} downloaded from the VaM Hub, {len(d.get('missing', []))} missing.")
            for x in d.get('substituted', []):
                L.append(f"- using {x['using']} for {x['package']} (exact version not installed; VaM does the same)")
            for x in d.get('downloaded', []):
                L.append(f"- downloaded {x['file']} ({x.get('license')}, by {x.get('creator')})")
            for x in d.get('missing', []):
                L.append(f"- **missing** {x['package'] if isinstance(x, dict) else x}: {x.get('reason') if isinstance(x, dict) else ''}")
        v = a.get('vam_export') or {}
        if v:
            L.append(f"VaM export: {v.get('request', {}).get('preset') or v.get('request', {}).get('scene')} in {v.get('seconds')} s")
        L.append('')
    if r.get('warnings'):
        L += ['## Warnings', ''] + [f'- {w}' for w in r['warnings']] + ['']
    if r.get('unsupported'):
        L += ['## Known fidelity differences', ''] + [f'- {u}' for u in r['unsupported']] + ['']
    if r.get('source', {}).get('notes'):
        L += ['## Exporter notes', ''] + [f'- {n}' for n in r['source']['notes']] + ['']
    L += ['## Not verified by this report', '', '- Appearance on the Quest headset (lighting, shader look, performance) is not measured here.',
          '- Silhouette IoU and round-trip error check geometry preservation, not shading fidelity.', '']
    return '\n'.join(L)
