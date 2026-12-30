# Schemas

| File | Origin |
|---|---|
| `connection`, `state`, `visualization` | [VDA 5050 3.0.1](https://github.com/VDA5050/VDA5050/tree/3.0.1/json_schemas), unmodified, under [their license](VDA5050-LICENSE.txt) |
| `config` | Kuebiko's own message, version 1.0.0 |
| `sensors` | Kuebiko's own message, version 1.1.0: 1.0.0 had no `lastMovedAt` |

Do not edit the first three. To change version, download them again and update `VDA_VERSION` in
[contract.py](../contract.py).
