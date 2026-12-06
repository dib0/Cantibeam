# Quelea database fixtures

Real HSQLDB 2.7.4 databases (the version Quelea ships) with the schema Hibernate creates
for Quelea's `songs`, `theme` and `textShadow` entities. `Gen.java.txt` is the generator.

- `clean`: cleanly shut down; everything is in `.script`.
- `checkpointed`: checkpoint, then an update, a delete and an insert that live only in `.log`.
- `logonly`: never checkpointed; the whole database must be rebuilt from `.log`.

Song 1 has a Java-serialized `HashMap` of translations stored as a BLOB in `.lobs`.
