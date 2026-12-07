import 'dart:convert';
import 'dart:typed_data';

import 'package:cryptography/cryptography.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:path/path.dart' as p;
import 'package:sqflite/sqflite.dart';

import '../core/app_config.dart';
import '../domain/models.dart';

abstract interface class LocalStore {
  Future<List<DriverSession>> sessions();
  Future<void> saveSessions(List<DriverSession> sessions);
  Future<Json?> read(String kind, String id);
  Future<List<Json>> list(String kind);
  Future<void> write(String kind, String id, Json value);
  Future<void> delete(String kind, String id);
}

class EncryptedStore implements LocalStore {
  EncryptedStore({FlutterSecureStorage? secure})
    : _secure =
          secure ??
          const FlutterSecureStorage(
            iOptions: IOSOptions(
              accessibility: KeychainAccessibility.first_unlock_this_device,
            ),
          );
  final FlutterSecureStorage _secure;
  final _cipher = AesGcm.with256bits();
  Future<(Database, SecretKey)>? _opening;
  Future<(Database, SecretKey)> _open() => _opening ??= _initialize();
  Future<(Database, SecretKey)> _initialize() async {
    final db = await openDatabase(
      p.join(await getDatabasesPath(), 'strata_driver.db'),
      version: 1,
      onConfigure: (db) async {
        await db.execute('PRAGMA secure_delete = ON');
      },
      onCreate: (db, _) => db.execute(
        'CREATE TABLE records(kind TEXT NOT NULL, id TEXT NOT NULL, body BLOB NOT NULL, PRIMARY KEY(kind,id))',
      ),
    );
    var storedKey = await _secure.read(key: 'strata_vault_key_v1');
    if (storedKey == null) {
      final count =
          Sqflite.firstIntValue(
            await db.rawQuery('SELECT COUNT(*) FROM records'),
          ) ??
          0;
      if (count > 0) {
        await db.close();
        throw const AppFailure(
          'No se encuentra la clave local. No se han borrado los datos pendientes.',
        );
      }
      storedKey = base64Encode(
        await (await _cipher.newSecretKey()).extractBytes(),
      );
      await _secure.write(key: 'strata_vault_key_v1', value: storedKey);
    }
    return (db, SecretKey(base64Decode(storedKey)));
  }

  @override
  Future<List<DriverSession>> sessions() async {
    final raw = await _secure.read(key: 'strata_sessions_v1');
    if (raw == null) return [];
    return (jsonDecode(raw) as List)
        .map((s) => DriverSession.fromJson(jsonObject(s)))
        .toList();
  }

  @override
  Future<void> saveSessions(List<DriverSession> sessions) => _secure.write(
    key: 'strata_sessions_v1',
    value: jsonEncode(sessions.map((s) => s.toJson()).toList()),
  );
  Future<Json> _decode(
    String kind,
    String id,
    dynamic bytes,
    SecretKey key,
  ) async {
    final box = SecretBox.fromConcatenation(
      Uint8List.fromList(List<int>.from(bytes as List)),
      nonceLength: 12,
      macLength: 16,
    );
    final plain = await _cipher.decrypt(
      box,
      secretKey: key,
      aad: utf8.encode('$kind:$id'),
    );
    return jsonObject(jsonDecode(utf8.decode(plain)));
  }

  @override
  Future<Json?> read(String kind, String id) async {
    final (db, key) = await _open();
    final rows = await db.query(
      'records',
      where: 'kind=? AND id=?',
      whereArgs: [kind, id],
    );
    return rows.isEmpty ? null : _decode(kind, id, rows.first['body'], key);
  }

  @override
  Future<List<Json>> list(String kind) async {
    final (db, key) = await _open();
    final rows = await db.query('records', where: 'kind=?', whereArgs: [kind]);
    return Future.wait(
      rows.map((r) => _decode(kind, r['id'] as String, r['body'], key)),
    );
  }

  @override
  Future<void> write(String kind, String id, Json value) async {
    final (db, key) = await _open();
    final encrypted = await _cipher.encrypt(
      utf8.encode(jsonEncode(value)),
      secretKey: key,
      nonce: _cipher.newNonce(),
      aad: utf8.encode('$kind:$id'),
    );
    await db.insert('records', {
      'kind': kind,
      'id': id,
      'body': Uint8List.fromList(encrypted.concatenation()),
    }, conflictAlgorithm: ConflictAlgorithm.replace);
  }

  @override
  Future<void> delete(String kind, String id) async {
    final (db, _) = await _open();
    await db.delete('records', where: 'kind=? AND id=?', whereArgs: [kind, id]);
  }
}
