// Opt-in early access check. All data is synthetic. Nothing is written to browser storage.
window.blabboCheckKnowledge = async function (key, report) {
  'use strict';
  const name = 'Approval check ' + crypto.randomUUID().slice(0, 8);
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
  const publicCode = 'CORAL-' + crypto.randomUUID().slice(0, 6).toUpperCase();
  const privateCode = 'ORBIT-' + crypto.randomUUID().slice(0, 6).toUpperCase();
  const publicQuestion = 'What is the exact lighthouse access code for Cedar Point?';
  const privateQuestion = 'What is the exact telescope calibration code for Maple Observatory?';
  let library, agent, agentTag, step, result;
  function progress(message) {
    step = message;
    report(name + ' · ' + step);
  }
  function ensure(ok) { if (!ok) throw Error('Unexpected result'); }

  async function manage(method, path, body, tag) {
    const headers = { Authorization: 'Bearer ' + key };
    if (method !== 'GET') headers['Idempotency-Key'] = crypto.randomUUID();
    if (tag) headers['If-Match'] = tag;
    if (body) headers['Content-Type'] = 'application/json';
    const send = () => fetch('/api/v1/' + path, { method, headers, body: JSON.stringify(body),
      credentials: 'omit', cache: 'no-store', redirect: 'error', signal: AbortSignal.timeout(65000) });
    const res = await send().catch(send);
    if (!res.ok) throw Error('HTTP ' + res.status);
    if (res.status === 204) return;
    const data = await res.json();
    if (path === agent || path.startsWith(agent + '/')) agentTag = res.headers.get('ETag');
    return data;
  }
  async function libraryWrite(method, suffix, body) {
    const current = await manage('GET', library);
    return manage(method, library + suffix, body, current.etag);
  }

  async function remove(path, isLibrary) {
    if (!path) return true;
    for (let i = 0; i < 40; i++) {
      let current;
      try { current = await manage('GET', path); }
      catch (error) {
        if (error.message === 'HTTP 404') return true;
        await delay(4000);
        continue;
      }
      try {
        if (isLibrary && current.state === 'Deleting')
          await manage('POST', path + '/progress', undefined, current.etag);
        else if (!isLibrary && current.enabled)
          await manage('POST', path + '/disable', undefined, agentTag);
        else await manage('DELETE', path, undefined, isLibrary ? current.etag : agentTag);
      } catch { /* Read a fresh revision before retrying. */ }
      if (isLibrary) await delay(5000);
    }
    return false;
  }

  try {
    progress('Creating a temporary library');
    library = 'libraries/' + (await manage('POST', 'libraries', { name })).id;
    progress('Saving two sample documents');
    for (const [title, text] of [
      ['Cedar Point guide', 'Cedar Point lighthouse access instructions. The exact lighthouse access code for Cedar Point is ' + publicCode + '. Present this code to the lighthouse attendant.'],
      ['Maple Observatory guide', 'Maple Observatory telescope calibration instructions. The exact telescope calibration code for Maple Observatory is ' + privateCode + '. Enter the calibration code in the observatory console.']
    ]) await libraryWrite('POST', '/sources', { kind: 'text', title, text, permission: true });
    const added = await manage('GET', library);
    ensure(added.sources.length === 2);
    progress('Starting Bedrock indexing');
    await libraryWrite('POST', '/sync');
    let ready;
    for (let i = 0; i < 100; i++) {
      ready = await manage('GET', library);
      progress('Indexing documents · ' + ready.sources.filter(s => s.indexed).length + ' of 2 ready');
      if (ready.state === 'Ready' || ready.state === 'Failed') break;
      await delay(8000);
    }
    ensure(ready.state === 'Ready' && ready.sources.every(s => s.indexed));
    const approved = ready.sources.find(s => s.name === 'Cedar Point guide');
    const withheld = ready.sources.find(s => s.name === 'Maple Observatory guide');
    progress('Approving only Cedar Point');
    const created = await manage('POST', 'agents', { name, origins: [location.origin],
      defaultModel: 'haiku', lockModelFamily: true, allowedModelFamilies: ['haiku'],
      systemPrompt: 'Answer questions only from the assigned documents. Include the exact code and cite its source.',
      limits: { turnsPerDay: 5, turnsPerSessionPerHour: 2, turnsPerIpPerHour: 5 } });
    agent = 'agents/' + created.id;
    await manage('GET', agent);
    await manage('PUT', agent + '/knowledge', { libraries: [ready.id], required: true,
      visitorSources: [] }, agentTag);
    const selection = await manage('GET', agent + '/knowledge');
    ensure(selection.sources.length === 2 && selection.sources.every(s =>
      s.status.draftApproval === 'Private' && s.status.visitorAccess === 'Off' && s.status.canApprove));
    await manage('PATCH', agent + '/knowledge', {
      sourceId: approved.id, sourceVersion: approved.approvalVersion, approved: true
    }, agentTag);
    const draft = await manage('GET', agent + '/knowledge');
    ensure(draft.sources.find(s => s.sourceId === approved.id)?.status.draftApproval === 'Approved' &&
      draft.sources.find(s => s.sourceId === withheld.id)?.status.draftApproval === 'Private' &&
      draft.sources.every(s => s.status.visitorAccess === 'Off'));
    progress('Checking owner retrieval of Maple Observatory');
    const ownerHits = await manage('POST', library + '/search', { agentId: created.id, query: privateQuestion });
    ensure(ownerHits.some(hit => hit.sourceId === withheld.id && hit.text.includes(privateCode)));
    progress('Publishing one approved source');
    await manage('POST', agent + '/publish', undefined, agentTag);
    const { published } = await manage('GET', agent + '/knowledge');
    ensure(published.required && published.visitorSources.length === 1 && published.visitorSources[0].sourceId === approved.id);
    await manage('POST', agent + '/enable', undefined, agentTag);
    progress('Testing approved answer and citation without cookies');
    const yes = await window.blabboVisitorCheck(created.id, publicQuestion, privateCode);
    ensure(yes.text.toUpperCase().includes(publicCode) && yes.citations.length === 1 &&
      yes.citations[0].title === approved.name && yes.citations[0].citedText.includes(publicCode));
    progress('Testing the withheld question in a new visitor session');
    const no = await window.blabboVisitorCheck(created.id, privateQuestion, privateCode);
    ensure(no.citations.length === 0 && no.text.includes('find an answer in the assigned documentation'));
    result = 'Owner found Maple Observatory. Visitors received the Cedar Point code and citation, and no answer or citation for Maple Observatory.';
  } catch (error) {
    result = 'Check stopped at “' + step + '”' + (/^HTTP \d+$/.test(error.message) ? ' (' + error.message + ')' : '') + '.';
  } finally {
    report(result + ' Cleaning up ' + name + '…');
    const removedAgent = await remove(agent, false);
    const removedLibrary = await remove(library, true);
    report(result + (removedAgent && removedLibrary ? ' Cleanup complete.' : ' Check Agents and Knowledge for ' + name + '.'));
  }
};
