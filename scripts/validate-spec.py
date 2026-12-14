#!/usr/bin/env python3
"""Static package consistency checks. Requires PyYAML and jsonschema. Not a full OAS validator."""
from pathlib import Path
import csv, json, re
import yaml
from jsonschema import Draft202012Validator

root = Path(__file__).resolve().parents[1]
load = lambda p: json.loads((root / p).read_text())
api = yaml.safe_load((root / 'contracts/openapi.yaml').read_text())
assert api['openapi'] == '3.1.0'
scopes = set(api['components']['schemas']['TokenInput']['properties']['scopes']['items']['enum'])
ops = {}
for path, methods in api['paths'].items():
    for method, operation in methods.items():
        name = operation['operationId']
        assert name not in ops, name
        ops[name] = operation
        assert set(operation['x-required-scopes']) <= scopes, name
        declared = {p['name'] for p in operation['parameters'] if p['in'] == 'path' and p['required']}
        assert declared == set(re.findall(r'\{(\w+)\}', path)), name
        assert any(k.startswith('2') for k in operation['responses']), name

def walk(value):
    if isinstance(value, dict):
        if '$ref' in value:
            ref = value['$ref']; assert ref.startswith('#/'), ref
            target = api
            for segment in ref[2:].split('/'):
                target = target[segment.replace('~1','/').replace('~0','~')]
        for v in value.values(): walk(v)
    elif isinstance(value, list):
        for v in value: walk(v)
walk(api)
for name, schema in api['components']['schemas'].items():
    Draft202012Validator.check_schema(schema)
mcp = load('contracts/mcp-tools.json')['tools']
assert len({t['name'] for t in mcp}) == len(mcp)
for tool in mcp:
    assert tool['x-rest-operation'] in ops, tool['name']
    assert tool['x-required-scopes'] == ops[tool['x-rest-operation']]['x-required-scopes'], tool['name']
    for key in ('inputSchema','outputSchema'):
        Draft202012Validator.check_schema(tool[key])
        assert tool[key]['type'] == 'object', tool['name']
for path in root.glob('contracts/*.schema.json'):
    Draft202012Validator.check_schema(json.loads(path.read_text()))
features = load('planning/features.json')['features']
tasks = load('planning/backlog.json')['tasks']
with (root / 'planning/acceptance-tests.csv').open() as f: cases = list(csv.DictReader(f))
with (root / 'planning/traceability.csv').open() as f: trace = list(csv.DictReader(f))
assert len({x['id'] for x in features}) == len(features)
assert len({x['testId'] for x in cases}) == len(cases)
assert len({x['id'] for x in tasks}) == len(tasks)
case_ids = {x['testId']: x['featureId'] for x in cases}
assert set(case_ids) == {i for x in features for i in x['acceptanceTestIds']}
assert set(ops) == {i for x in features for i in x['operations']}
assert {x['featureId'] for x in trace} == {x['id'] for x in features}
seen = set(); taskmap = {t['id']: t for t in tasks}
for task in tasks:
    assert set(task['dependsOn']) <= seen, task['id']
    seen.add(task['id'])
for feature in features:
    id = feature['id']; assert all(case_ids[c] == id for c in feature['acceptanceTestIds'])
    assert id in taskmap[feature['taskId']]['featureIds']
    assert id in taskmap[feature['validationTaskId']]['validationFeatureIds']
    assert int(feature['validationTaskId'][1:]) >= int(feature['taskId'][1:])
    for doc in feature['specification'].split(';'):
        assert (root / 'docs' / (doc+'.md')).is_file(), doc
    assert id in (root/'docs/02-requirements.md').read_text()
print(f'PASS: {len(ops)} unique REST operations, {len(api["components"]["schemas"])} OpenAPI component schemas, {len(mcp)} MCP tools, 2 portable archive schemas.')
print(f'PASS: {len(features)} features, {len(cases)} unique acceptance cases, {len(tasks)} dependency-ordered tasks; complete operation and feature traceability.')
print('PASS: JSON Schema 2020-12 syntax checks, local OpenAPI references, scope names and path parameters.')
print('LIMITATION: static consistency only; full OpenAPI specification validation, contract/runtime tests and device/client testing are implementation gates.')
