import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { createAuth } from '../auth.js';
import { openAppDb } from '../app-db.js';

test('public registration persists a viewer account in SQLite without granting control roles', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'nhakinh-register-'));
  const filename = path.join(dir, 'app.sqlite');
  const usersFile = path.join(dir, 'users.json');
  let store = openAppDb(filename);
  try {
    let auth = createAuth({ usersFile, userStore: store });
    assert.deepEqual(auth.register('garden_user', 'a-long-test-password'), {
      user: 'garden_user',
      role: 'viewer',
    });
    assert.equal(auth.register('garden_user', 'another-long-password').error, 'username_taken');
    assert.equal(auth.register('bad name', 'a-long-test-password').error, 'invalid_username');
    assert.equal(auth.register('validname', 'short').error, 'invalid_password');
    assert.equal(auth.login('garden_user', 'a-long-test-password', '127.0.0.1').role, 'viewer');
    assert.equal(auth.login('garden_user', 'wrong-password', '127.0.0.1').error, 'sai tai khoan hoac mat khau');
    assert.equal(store.listUsers()[0].role, 'viewer');
    assert.equal(store.listUsers()[0].hash.includes('a-long-test-password'), false);

    store.close();
    store = openAppDb(filename);
    auth = createAuth({ usersFile, userStore: store });
    assert.equal(auth.login('garden_user', 'a-long-test-password', '127.0.0.1').role, 'viewer');
  } finally {
    store.close();
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
